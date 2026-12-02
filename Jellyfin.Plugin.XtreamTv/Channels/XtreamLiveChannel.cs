using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Playback;
using Jellyfin.Plugin.XtreamTv.Xtream;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Channels;

/// <summary>
/// Live TV as browsable folders: categories first, channels loaded only when a category is opened.
/// </summary>
public class XtreamLiveChannel : IChannel, IRequiresMediaInfoCallback, IDisableMediaSourceDisplay
{
    private const string CategoryPrefix = "livecat_";
    private const string StreamPrefix = "live_";

    private readonly XtreamClient _client;
    private readonly StreamSourceBuilder _sourceBuilder;
    private readonly ILogger<XtreamLiveChannel> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamLiveChannel"/> class.
    /// </summary>
    /// <param name="client">The Xtream API client.</param>
    /// <param name="sourceBuilder">Builds playable media sources.</param>
    /// <param name="logger">Logger.</param>
    public XtreamLiveChannel(XtreamClient client, StreamSourceBuilder sourceBuilder, ILogger<XtreamLiveChannel> logger)
    {
        _client = client;
        _sourceBuilder = sourceBuilder;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Xtream Live TV";

    /// <inheritdoc />
    public string Description => "Live TV from your Xtream provider, by category.";

    /// <inheritdoc />
    public string DataVersion
    {
        get
        {
            // Changing provider, account or the adult filter makes Jellyfin drop its cached folders.
            var config = Plugin.Instance?.Configuration;
            var connection = XtreamConnection.FromConfiguration(config);
            return (connection?.CacheKey() ?? "none") + "|adult:" + (config?.HideAdultContent ?? true) + "|v3";
        }
    }

    /// <inheritdoc />
    public string HomePageUrl => string.Empty;

    /// <inheritdoc />
    public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

    /// <inheritdoc />
    public InternalChannelFeatures GetChannelFeatures()
    {
        return new InternalChannelFeatures
        {
            MediaTypes = [ChannelMediaType.Video],
            ContentTypes = [ChannelMediaContentType.Clip],
        };
    }

    /// <inheritdoc />
    public bool IsEnabledFor(string userId)
    {
        return XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration) is not null;
    }

    /// <inheritdoc />
    public async Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
    {
        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (connection is null)
        {
            return new ChannelItemResult();
        }

        var hideAdult = Plugin.Instance?.Configuration.HideAdultContent ?? true;

        if (string.IsNullOrEmpty(query.FolderId))
        {
            return await GetCategoriesAsync(connection, hideAdult, cancellationToken).ConfigureAwait(false);
        }

        if (query.FolderId.StartsWith(CategoryPrefix, StringComparison.Ordinal))
        {
            var categoryId = query.FolderId[CategoryPrefix.Length..];
            return await GetStreamsAsync(connection, categoryId, hideAdult, cancellationToken).ConfigureAwait(false);
        }

        return new ChannelItemResult();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (connection is null || !id.StartsWith(StreamPrefix, StringComparison.Ordinal))
        {
            return [];
        }

        var streamId = id[StreamPrefix.Length..];

        // The stream URL is built here, at play time, so the login never gets saved in Jellyfin's database.
        var source = await _sourceBuilder.BuildAsync(
            "live:" + streamId,
            connection.LiveStreamUrl(streamId, "ts"),
            "ts",
            isLive: true,
            cancellationToken).ConfigureAwait(false);

        return [source];
    }

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken)
    {
        return Task.FromResult(new DynamicImageResponse { HasImage = false });
    }

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedChannelImages()
    {
        return [];
    }

    private async Task<ChannelItemResult> GetCategoriesAsync(XtreamConnection connection, bool hideAdult, CancellationToken cancellationToken)
    {
        var categories = await _client.GetLiveCategoriesAsync(connection, cancellationToken).ConfigureAwait(false);

        var items = categories
            .Where(c => !hideAdult || !AdultFilter.IsAdultName(c.Name))
            .Select(c => new ChannelItemInfo
            {
                Id = CategoryPrefix + c.Id,
                Name = c.Name,
                Type = ChannelItemType.Folder,
                FolderType = ChannelFolderType.Container,
            })
            .ToList();

        _logger.LogInformation("Xtream TV: listed {Count} live categories", items.Count);
        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
    }

    private async Task<ChannelItemResult> GetStreamsAsync(XtreamConnection connection, string categoryId, bool hideAdult, CancellationToken cancellationToken)
    {
        var streams = await _client.GetLiveStreamsAsync(connection, categoryId, cancellationToken).ConfigureAwait(false);

        var items = streams
            .Where(s => !hideAdult || (!s.IsAdult && !AdultFilter.IsAdultName(s.Name)))
            .OrderBy(s => s.Number ?? int.MaxValue)
            .Select(s => new ChannelItemInfo
            {
                Id = StreamPrefix + s.StreamId,
                Name = s.Name,
                ImageUrl = s.Icon,
                Type = ChannelItemType.Media,
                MediaType = ChannelMediaType.Video,
                ContentType = ChannelMediaContentType.Clip,
                IsLiveStream = true,
            })
            .ToList();

        _logger.LogInformation("Xtream TV: listed {Count} channels in category {CategoryId}", items.Count, categoryId);
        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
    }
}
