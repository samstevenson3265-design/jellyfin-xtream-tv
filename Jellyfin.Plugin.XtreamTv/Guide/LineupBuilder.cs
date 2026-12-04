using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Xtream;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Guide;

/// <summary>
/// One channel in the guide.
/// </summary>
/// <param name="Number">The channel number, Sky-style.</param>
/// <param name="Name">The name shown in the guide.</param>
/// <param name="Group">The group, e.g. "UK Sports".</param>
/// <param name="StreamId">The provider's stream id.</param>
/// <param name="EpgChannelId">The provider's guide id, if any.</param>
/// <param name="Icon">The channel logo, if any.</param>
/// <param name="BackupFor">For a backup channel, the number of the channel it backs up.</param>
public record GuideChannel(int Number, string Name, string Group, string StreamId, string? EpgChannelId, string? Icon, int? BackupFor);

/// <summary>
/// The whole guide line-up, built from the provider's channel list and the line-up rules.
/// </summary>
public sealed class Lineup
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Lineup"/> class.
    /// </summary>
    /// <param name="channels">The channels, in number order.</param>
    public Lineup(IReadOnlyList<GuideChannel> channels)
    {
        Channels = channels;
        ByNumber = channels.ToDictionary(c => c.Number);
    }

    /// <summary>
    /// Gets the channels, in number order.
    /// </summary>
    public IReadOnlyList<GuideChannel> Channels { get; }

    /// <summary>
    /// Gets the channels by number.
    /// </summary>
    public IReadOnlyDictionary<int, GuideChannel> ByNumber { get; }
}

/// <summary>
/// Builds the guide line-up: matches each line-up rule to the provider's channels, gives the best
/// quality version the channel number, and turns spare versions of sports channels into backups.
/// </summary>
public sealed partial class LineupBuilder
{
    private const int QualityUhd = 6;
    private const int QualityFhd50 = 5;
    private const int QualityFhd = 4;
    private const int QualityHd = 3;
    private const int QualityUnknown = 2;
    private const int QualitySd = 1;

    private static readonly TimeSpan _maxAge = TimeSpan.FromHours(6);
    private static readonly TimeSpan _regexTimeout = TimeSpan.FromMilliseconds(250);

    private readonly XtreamClient _client;
    private readonly ILogger<LineupBuilder> _logger;
    private readonly Lazy<LineupDefinition> _definition = new(LineupDefinition.LoadEmbedded);
    private readonly SemaphoreSlim _lock = new(1, 1);

    private Lineup? _last;
    private string? _lastKey;
    private DateTime _lastBuiltUtc;

    /// <summary>
    /// Initializes a new instance of the <see cref="LineupBuilder"/> class.
    /// </summary>
    /// <param name="client">The Xtream API client.</param>
    /// <param name="logger">Logger.</param>
    public LineupBuilder(XtreamClient client, ILogger<LineupBuilder> logger)
    {
        _client = client;
        _logger = logger;
    }

    /// <summary>
    /// Gets the version of the line-up rules.
    /// </summary>
    public int RulesVersion => _definition.Value.Version;

    /// <summary>
    /// Gets the line-up, building it if needed.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="allowCached">Whether a line-up built in the last few hours may be reused.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The line-up.</returns>
    public async Task<Lineup> GetAsync(XtreamConnection connection, bool allowCached, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var key = connection.CacheKey();
            if (allowCached
                && _last is not null
                && string.Equals(_lastKey, key, StringComparison.Ordinal)
                && DateTime.UtcNow - _lastBuiltUtc < _maxAge)
            {
                return _last;
            }

            var streams = await _client.GetAllLiveStreamsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (streams.Count == 0 && _last is not null)
            {
                // The provider didn't answer properly: keep the line-up we have.
                _logger.LogWarning("Xtream TV: the provider returned no channels; keeping the previous guide line-up");
                return _last;
            }

            var lineup = Build(_definition.Value, streams, _logger);
            _last = lineup;
            _lastKey = key;
            _lastBuiltUtc = DateTime.UtcNow;
            return lineup;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Builds a line-up from the rules and the provider's channel list.
    /// </summary>
    /// <param name="definition">The line-up rules.</param>
    /// <param name="streams">Every live channel the provider has, in the provider's order.</param>
    /// <param name="logger">Logger.</param>
    /// <returns>The line-up.</returns>
    public static Lineup Build(LineupDefinition definition, IReadOnlyList<XtreamLiveStream> streams, ILogger logger)
    {
        var indexed = streams.Select((stream, order) => (Stream: stream, Order: order, Name: Normalize(stream.Name))).ToList();
        var byCategory = indexed
            .GroupBy(x => x.Stream.CategoryId ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var backupGroups = new HashSet<string>(definition.BackupGroups, StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var mains = new List<GuideChannel>();
        var spares = new List<(LineupRule Rule, XtreamLiveStream Stream, int Quality, int Order)>();
        var missing = 0;

        foreach (var rule in definition.Channels)
        {
            Regex pattern;
            try
            {
                pattern = new Regex(rule.Match, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, _regexTimeout);
            }
            catch (ArgumentException)
            {
                logger.LogWarning("Xtream TV: line-up rule for {Number} has an invalid pattern", rule.Number);
                continue;
            }

            var pool = indexed;
            if (rule.Categories.Count > 0)
            {
                pool = [];
                foreach (var category in rule.Categories)
                {
                    if (byCategory.TryGetValue(category, out var inCategory))
                    {
                        pool.AddRange(inCategory);
                    }
                }
            }

            var candidates = pool
                .Where(x => !used.Contains(x.Stream.StreamId) && IsMatch(pattern, x.Name))
                .Select(x => (x.Stream, x.Order, Quality: QualityOf(x.Name)))
                .OrderByDescending(x => x.Quality)
                .ThenBy(x => x.Order)
                .ToList();

            if (candidates.Count == 0)
            {
                missing++;
                continue;
            }

            foreach (var candidate in candidates)
            {
                used.Add(candidate.Stream.StreamId);
            }

            var best = candidates[0];
            var name = rule.Name;
            if (rule.NameFromLastWord)
            {
                name = rule.Name + " " + LastWord(best.Stream.Name);
            }
            else if (best.Quality == QualityUhd && !UhdWord().IsMatch(name))
            {
                name += " UHD";
            }

            mains.Add(new GuideChannel(rule.Number, name, rule.Group, best.Stream.StreamId, EmptyToNull(best.Stream.EpgChannelId), best.Stream.Icon, null));

            if (backupGroups.Contains(rule.Group))
            {
                spares.AddRange(candidates.Skip(1).Select(c => (rule, c.Stream, c.Quality, c.Order)));
            }
        }

        // Backups: in channel number order, best quality first, on the first free numbers from 801.
        var taken = new HashSet<int>(mains.Select(m => m.Number));
        var next = definition.BackupStart;
        var backups = new List<GuideChannel>();
        foreach (var spare in spares.OrderBy(s => s.Rule.Number).ThenByDescending(s => s.Quality).ThenBy(s => s.Order))
        {
            while (taken.Contains(next))
            {
                next++;
            }

            var name = spare.Rule.NameFromLastWord
                ? spare.Rule.Name + " " + LastWord(spare.Stream.Name)
                : spare.Rule.Name + " (" + BackupLabel(Normalize(spare.Stream.Name), spare.Quality) + ")";

            backups.Add(new GuideChannel(next, name, "Backup Sports", spare.Stream.StreamId, EmptyToNull(spare.Stream.EpgChannelId), spare.Stream.Icon, spare.Rule.Number));
            taken.Add(next);
            next++;
        }

        var all = mains.Concat(backups).OrderBy(c => c.Number).ToList();
        logger.LogInformation(
            "Xtream TV: guide line-up has {Count} channels ({Backups} backups); {Missing} line-up channels not found at the provider",
            all.Count,
            backups.Count,
            missing);

        return new Lineup(all);
    }

    private static bool IsMatch(Regex pattern, string name)
    {
        try
        {
            return pattern.IsMatch(name);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string Normalize(string name) => Spaces().Replace(name, " ").Trim();

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string LastWord(string name)
    {
        var normalized = Normalize(name);
        var space = normalized.LastIndexOf(' ');
        return space < 0 ? normalized : normalized[(space + 1)..];
    }

    private static int QualityOf(string name)
    {
        if (UhdWord().IsMatch(name))
        {
            return QualityUhd;
        }

        if (Fhd50().IsMatch(name))
        {
            return QualityFhd50;
        }

        if (FhdWord().IsMatch(name))
        {
            return QualityFhd;
        }

        if (HdWord().IsMatch(name) || name.Contains("ᴴᴰ", StringComparison.Ordinal))
        {
            return QualityHd;
        }

        return SdWord().IsMatch(name) ? QualitySd : QualityUnknown;
    }

    private static string BackupLabel(string name, int quality)
    {
        if (name.Contains("(IRE)", StringComparison.OrdinalIgnoreCase))
        {
            return "Ireland feed";
        }

        return quality switch
        {
            QualityUhd => "UHD",
            QualityFhd50 => "FHD 50fps",
            QualityFhd => "FHD",
            QualityHd => "HD",
            QualitySd => "SD",
            _ => "alt",
        };
    }

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\b(UHD|4K)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UhdWord();

    [GeneratedRegex(@"\bFHD\b.*\b50\s?FPS\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Fhd50();

    [GeneratedRegex(@"\b(FHD|Full HD)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FhdWord();

    [GeneratedRegex(@"\bHD\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HdWord();

    [GeneratedRegex(@"\bSD\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SdWord();
}
