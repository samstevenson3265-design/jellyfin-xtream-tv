using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Guide;
using Jellyfin.Plugin.XtreamTv.Playback;
using Jellyfin.Plugin.XtreamTv.Xtream;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.LiveTv;

/// <summary>
/// A Live TV tuner for Jellyfin's own guide: offers the line-up's channels, Sky-numbered, and plays
/// them through the same fast route as the Xtream Live TV folders.
/// </summary>
public sealed class XtreamTunerHost : ITunerHost, IConfigurableTunerHost
{
    /// <summary>
    /// The tuner type, as stored in Jellyfin's Live TV settings.
    /// </summary>
    public const string TunerType = "xtream-tv";

    private readonly IConfigurationManager _configurationManager;
    private readonly LineupBuilder _lineupBuilder;
    private readonly StreamSourceBuilder _sourceBuilder;
    private readonly ILogger<XtreamTunerHost> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamTunerHost"/> class.
    /// </summary>
    /// <param name="configurationManager">Jellyfin's configuration manager.</param>
    /// <param name="lineupBuilder">The line-up builder.</param>
    /// <param name="sourceBuilder">The stream source builder.</param>
    /// <param name="logger">Logger.</param>
    public XtreamTunerHost(
        IConfigurationManager configurationManager,
        LineupBuilder lineupBuilder,
        StreamSourceBuilder sourceBuilder,
        ILogger<XtreamTunerHost> logger)
    {
        _configurationManager = configurationManager;
        _lineupBuilder = lineupBuilder;
        _sourceBuilder = sourceBuilder;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Xtream TV";

    /// <inheritdoc />
    public string Type => TunerType;

    /// <inheritdoc />
    public bool IsSupported => true;

    /// <inheritdoc />
    public async Task<List<ChannelInfo>> GetChannels(bool enableCache, CancellationToken cancellationToken)
    {
        var tuner = GetTuner();
        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (tuner is null || connection is null)
        {
            return [];
        }

        var lineup = await _lineupBuilder.GetAsync(connection, enableCache, cancellationToken).ConfigureAwait(false);
        return lineup.Channels.Select(c => new ChannelInfo
        {
            Id = GuideFileBuilder.ChannelId(c.Number),
            TunerChannelId = GuideFileBuilder.ChannelId(c.Number),
            Number = c.Number.ToString(CultureInfo.InvariantCulture),
            Name = c.Name,
            ChannelType = ChannelType.TV,
            ChannelGroup = c.Group,
            Tags = [c.Group],
            ImageUrl = c.Icon,
            HasImage = c.Icon is not null,
            TunerHostId = tuner.Id,
        }).ToList();
    }

    /// <inheritdoc />
    public async Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(string channelId, CancellationToken cancellationToken)
    {
        // Jellyfin asks every tuner about every channel: only answer for ours.
        var source = await TryBuildSourceAsync(channelId, cancellationToken).ConfigureAwait(false);
        return source is null ? new List<MediaSourceInfo>() : new List<MediaSourceInfo> { source };
    }

    /// <inheritdoc />
    public async Task<ILiveStream> GetChannelStream(string channelId, string streamId, IList<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
    {
        // Jellyfin tries each tuner in turn and moves on when one throws FileNotFoundException.
        var source = await TryBuildSourceAsync(channelId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException("Not an Xtream TV channel.");

        var liveStream = new XtreamTunerStream(source, GetTuner()?.Id);
        await liveStream.Open(cancellationToken).ConfigureAwait(false);
        return liveStream;
    }

    /// <inheritdoc />
    public Task<List<TunerHostInfo>> DiscoverDevices(int discoveryDurationMs, CancellationToken cancellationToken)
    {
        return Task.FromResult(new List<TunerHostInfo>());
    }

    /// <inheritdoc />
    public Task Validate(TunerHostInfo info)
    {
        if (XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration) is null)
        {
            throw new InvalidOperationException("Set up your Xtream login in the Xtream TV plugin settings first.");
        }

        return Task.CompletedTask;
    }

    private TunerHostInfo? GetTuner()
    {
        var config = _configurationManager.GetConfiguration<LiveTvOptions>("livetv");
        return config.TunerHosts?.FirstOrDefault(t => string.Equals(t.Type, TunerType, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<MediaSourceInfo?> TryBuildSourceAsync(string channelId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(channelId)
            || !channelId.StartsWith(GuideFileBuilder.ChannelIdPrefix, StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(channelId.AsSpan(GuideFileBuilder.ChannelIdPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (connection is null)
        {
            return null;
        }

        var lineup = await _lineupBuilder.GetAsync(connection, allowCached: true, cancellationToken).ConfigureAwait(false);
        if (!lineup.ByNumber.TryGetValue(number, out var channel))
        {
            _logger.LogWarning("Xtream TV: channel {Number} is no longer in the line-up", number);
            return null;
        }

        // The stream URL is built here, at play time, so the login is never saved in Jellyfin's database.
        var source = await _sourceBuilder.BuildAsync(
            "live:" + channel.StreamId,
            connection.LiveStreamUrl(channel.StreamId, "ts"),
            "ts",
            isLive: true,
            cancellationToken).ConfigureAwait(false);

        source.Id = channelId + "_" + channel.StreamId;
        source.Name = channel.Name;
        source.RequiresOpening = true;
        source.RequiresClosing = true;
        source.IsInfiniteStream = true;
        return source;
    }
}
