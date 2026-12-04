using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Jellyfin.Plugin.XtreamTv.Xtream;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Guide;

/// <summary>
/// Writes the guide (XMLTV) for the line-up's channels from the provider's programme data, so
/// Jellyfin's own Live TV guide can show what's on now and next.
/// </summary>
public sealed partial class GuideFileBuilder
{
    /// <summary>
    /// The prefix of every guide channel id. Matches the tuner's channel ids, so Jellyfin pairs them up.
    /// </summary>
    public const string ChannelIdPrefix = "xtreamtv_";

    // The provider refuses bursts of guide requests (HTTP 429), so ask gently: two at a time, with a
    // short pause after each, and wait and retry when it says "too many".
    private const int ParallelFetches = 2;
    private const int MaxAttempts = 5;
    private static readonly TimeSpan _pause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _firstRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _maxAge = TimeSpan.FromHours(4);

    private readonly XtreamClient _client;
    private readonly LineupBuilder _lineupBuilder;
    private readonly ILogger<GuideFileBuilder> _logger;
    private readonly SemaphoreSlim _buildLock = new(1, 1);
    private readonly ConcurrentDictionary<string, IReadOnlyList<XtreamListing>> _lastGood = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _path;

    /// <summary>
    /// Initializes a new instance of the <see cref="GuideFileBuilder"/> class.
    /// </summary>
    /// <param name="client">The Xtream API client.</param>
    /// <param name="lineupBuilder">The line-up builder.</param>
    /// <param name="applicationPaths">Jellyfin's application paths.</param>
    /// <param name="logger">Logger.</param>
    public GuideFileBuilder(XtreamClient client, LineupBuilder lineupBuilder, IApplicationPaths applicationPaths, ILogger<GuideFileBuilder> logger)
    {
        _client = client;
        _lineupBuilder = lineupBuilder;
        _logger = logger;
        _path = Path.Combine(applicationPaths.CachePath, "xtream-tv", "guide.xml");
    }

    /// <summary>
    /// Gets the guide file, building it first if it is missing or more than a few hours old.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The file's path, or null if there is no guide (e.g. the provider isn't set up).</returns>
    public async Task<string?> GetFileAsync(CancellationToken cancellationToken)
    {
        if (!IsFresh())
        {
            await BuildAsync(force: false, cancellationToken).ConfigureAwait(false);
        }

        return File.Exists(_path) ? _path : null;
    }

    /// <summary>
    /// Builds the guide file.
    /// </summary>
    /// <param name="force">Whether to rebuild even if the file is fresh.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task BuildAsync(bool force, CancellationToken cancellationToken)
    {
        await _buildLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Someone else may have built it while we waited.
            if (!force && IsFresh())
            {
                return;
            }

            var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
            if (connection is null)
            {
                return;
            }

            var started = DateTime.UtcNow;
            var lineup = await _lineupBuilder.GetAsync(connection, allowCached: !force, cancellationToken).ConfigureAwait(false);

            // One request per guide id: backups share their main channel's programmes.
            var sources = lineup.Channels
                .Where(c => c.EpgChannelId is not null)
                .GroupBy(c => c.EpgChannelId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().StreamId, StringComparer.OrdinalIgnoreCase);

            var listings = new ConcurrentDictionary<string, IReadOnlyList<XtreamListing>>(StringComparer.OrdinalIgnoreCase);
            var failures = 0;
            using (var gate = new SemaphoreSlim(ParallelFetches))
            {
                await Task.WhenAll(sources.Select(async source =>
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        var result = await FetchAsync(connection, source.Value, cancellationToken).ConfigureAwait(false);
                        listings[source.Key] = result;
                        if (result.Count > 0)
                        {
                            _lastGood[source.Key] = result;
                        }

                        await Task.Delay(_pause, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        // Keep what we had for this channel rather than leave it blank.
                        Interlocked.Increment(ref failures);
                        if (_lastGood.TryGetValue(source.Key, out var previous))
                        {
                            listings[source.Key] = previous;
                        }

                        _logger.LogDebug(ex, "Xtream TV: couldn't get the guide for one channel");
                    }
                    finally
                    {
                        gate.Release();
                    }
                })).ConfigureAwait(false);
            }

            if (listings.IsEmpty && File.Exists(_path))
            {
                _logger.LogWarning("Xtream TV: the provider sent no guide data; keeping the previous guide");
                return;
            }

            var programmes = await WriteAsync(lineup, listings, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation(
                "Xtream TV: guide written: {Programmes} programmes for {Channels} channels in {Seconds:F0}s ({Failures} channels failed)",
                programmes,
                lineup.Channels.Count(c => c.EpgChannelId is not null && listings.TryGetValue(c.EpgChannelId, out var l) && l.Count > 0),
                (DateTime.UtcNow - started).TotalSeconds,
                failures);
        }
        finally
        {
            _buildLock.Release();
        }
    }

    private async Task<IReadOnlyList<XtreamListing>> FetchAsync(XtreamConnection connection, string streamId, CancellationToken cancellationToken)
    {
        var delay = _firstRetryDelay;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await _client.GetGuideListingsAsync(connection, streamId, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxAttempts)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay *= 2;
            }
        }
    }

    private bool IsFresh()
    {
        return File.Exists(_path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_path) < _maxAge;
    }

    private async Task<int> WriteAsync(Lineup lineup, IReadOnlyDictionary<string, IReadOnlyList<XtreamListing>> listings, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tempPath = _path + ".tmp";
        var programmes = 0;
        var oldest = DateTime.UtcNow.AddHours(-6);

        var settings = new XmlWriterSettings
        {
            Async = true,
            Encoding = new UTF8Encoding(false),
            Indent = false,
        };

        // Only channels that have programmes go in: the rest simply show no information in the guide.
        var withProgrammes = lineup.Channels
            .Select(c => (Channel: c, Listings: c.EpgChannelId is not null && listings.TryGetValue(c.EpgChannelId, out var l) ? l : null))
            .Where(x => x.Listings is { Count: > 0 })
            .ToList();

        var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await using (stream.ConfigureAwait(false))
        {
            var writer = XmlWriter.Create(stream, settings);
            await using (writer.ConfigureAwait(false))
            {
                await writer.WriteStartDocumentAsync().ConfigureAwait(false);
                await writer.WriteStartElementAsync(null, "tv", null).ConfigureAwait(false);
                await writer.WriteAttributeStringAsync(null, "generator-info-name", null, "Xtream TV").ConfigureAwait(false);

                foreach (var (channel, _) in withProgrammes)
                {
                    await writer.WriteStartElementAsync(null, "channel", null).ConfigureAwait(false);
                    await writer.WriteAttributeStringAsync(null, "id", null, ChannelId(channel.Number)).ConfigureAwait(false);
                    await writer.WriteElementStringAsync(null, "display-name", null, channel.Name).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(channel.Icon))
                    {
                        await writer.WriteStartElementAsync(null, "icon", null).ConfigureAwait(false);
                        await writer.WriteAttributeStringAsync(null, "src", null, channel.Icon).ConfigureAwait(false);
                        await writer.WriteEndElementAsync().ConfigureAwait(false);
                    }

                    await writer.WriteEndElementAsync().ConfigureAwait(false);
                }

                foreach (var (channel, channelListings) in withProgrammes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var category = CategoryFor(channel.Group);
                    foreach (var listing in channelListings!)
                    {
                        if (listing.EndUtc < oldest)
                        {
                            continue;
                        }

                        await WriteProgrammeAsync(writer, channel, listing, category).ConfigureAwait(false);
                        programmes++;
                    }
                }

                await writer.WriteEndElementAsync().ConfigureAwait(false);
                await writer.WriteEndDocumentAsync().ConfigureAwait(false);
            }
        }

        File.Move(tempPath, _path, overwrite: true);
        return programmes;
    }

    private static async Task WriteProgrammeAsync(XmlWriter writer, GuideChannel channel, XtreamListing listing, string? category)
    {
        var (title, subtitle, isLive, isNew) = SplitTitle(listing.Title);

        await writer.WriteStartElementAsync(null, "programme", null).ConfigureAwait(false);
        await writer.WriteAttributeStringAsync(null, "start", null, XmlTvTime(listing.StartUtc)).ConfigureAwait(false);
        await writer.WriteAttributeStringAsync(null, "stop", null, XmlTvTime(listing.EndUtc)).ConfigureAwait(false);
        await writer.WriteAttributeStringAsync(null, "channel", null, ChannelId(channel.Number)).ConfigureAwait(false);

        await writer.WriteElementStringAsync(null, "title", null, title).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(subtitle))
        {
            await writer.WriteElementStringAsync(null, "sub-title", null, subtitle).ConfigureAwait(false);
        }

        var description = CleanText(listing.Description);
        if (!string.IsNullOrEmpty(description))
        {
            await writer.WriteElementStringAsync(null, "desc", null, description).ConfigureAwait(false);
        }

        if (category is not null)
        {
            await writer.WriteElementStringAsync(null, "category", null, category).ConfigureAwait(false);
        }

        if (isNew)
        {
            await writer.WriteElementStringAsync(null, "new", null, string.Empty).ConfigureAwait(false);
        }

        if (isLive)
        {
            await writer.WriteElementStringAsync(null, "live", null, string.Empty).ConfigureAwait(false);
        }

        await writer.WriteEndElementAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the guide channel id for a channel number.
    /// </summary>
    /// <param name="number">The channel number.</param>
    /// <returns>The id.</returns>
    public static string ChannelId(int number) => ChannelIdPrefix + number.ToString(CultureInfo.InvariantCulture);

    private static string XmlTvTime(DateTime utc) => utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + " +0000";

    private static string? CategoryFor(string group)
    {
        // These words are the ones Jellyfin's guide uses for its Sports, News, Kids and Movies filters.
        if (group.Contains("Sport", StringComparison.OrdinalIgnoreCase)
            || group.Contains("EFL", StringComparison.OrdinalIgnoreCase)
            || group.Contains("UHD", StringComparison.OrdinalIgnoreCase))
        {
            return "Sports";
        }

        return group switch
        {
            "News" => "News",
            "Kids" => "Kids",
            "Movies" => "Movie",
            _ => null,
        };
    }

    private static (string Title, string? Subtitle, bool IsLive, bool IsNew) SplitTitle(string raw)
    {
        // Provider titles carry small-letter tags such as "ᴸᶦᵛᵉ" and "ᴺᵉʷ"; turn them into guide flags.
        var isLive = false;
        var isNew = false;
        var text = Tags().Replace(raw, m =>
        {
            var tag = m.Value.Normalize(NormalizationForm.FormKC);
            isLive |= tag.Equals("Live", StringComparison.OrdinalIgnoreCase);
            isNew |= tag.Equals("New", StringComparison.OrdinalIgnoreCase);
            return string.Empty;
        });

        text = CleanText(text) ?? raw.Trim();

        // Sky-style "Programme : Episode" titles.
        var split = text.IndexOf(" : ", StringComparison.Ordinal);
        if (split > 0 && split < text.Length - 3)
        {
            return (text[..split].Trim(), text[(split + 3)..].Trim(), isLive, isNew);
        }

        return (text, null, isLive, isNew);
    }

    private static string? CleanText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // Drop characters XML can't hold, and squeeze spaces.
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))
            {
                builder.Append(c);
            }
        }

        var cleaned = Spaces().Replace(builder.ToString(), " ").Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }

    [GeneratedRegex(@"\p{Lm}{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();
}
