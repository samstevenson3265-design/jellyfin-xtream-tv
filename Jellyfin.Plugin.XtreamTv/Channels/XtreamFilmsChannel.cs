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
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Channels;

/// <summary>
/// The provider's films, kept in their own "Xtream Films" section, apart from the local Movies library.
/// </summary>
public class XtreamFilmsChannel : IChannel, IRequiresMediaInfoCallback, IDisableMediaSourceDisplay
{
    /// <summary>The section name, also used to find it in Jellyfin.</summary>
    public const string ChannelName = "Xtream Films";

    private const string CategoryPrefix = "vodcat_";
    private const string FilmPrefix = "vod_";

    private readonly XtreamClient _client;
    private readonly StreamSourceBuilder _sourceBuilder;
    private readonly ILogger<XtreamFilmsChannel> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamFilmsChannel"/> class.
    /// </summary>
    /// <param name="client">The Xtream API client.</param>
    /// <param name="sourceBuilder">Builds playable media sources.</param>
    /// <param name="logger">Logger.</param>
    public XtreamFilmsChannel(XtreamClient client, StreamSourceBuilder sourceBuilder, ILogger<XtreamFilmsChannel> logger)
    {
        _client = client;
        _sourceBuilder = sourceBuilder;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => ChannelName;

    /// <inheritdoc />
    public string Description => "Films from your Xtream provider, kept apart from your own Movies library.";

    /// <inheritdoc />
    public string DataVersion
    {
        get
        {
            var config = Plugin.Instance?.Configuration;
            var connection = XtreamConnection.FromConfiguration(config);
            return (connection?.CacheKey() ?? "none") + "|" + CategoryFilter.For(config, CategoryKind.Vod).Version() + "|v2";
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
            ContentTypes = [ChannelMediaContentType.Movie],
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
        var config = Plugin.Instance?.Configuration;
        var connection = XtreamConnection.FromConfiguration(config);
        if (connection is null)
        {
            return new ChannelItemResult();
        }

        var filter = CategoryFilter.For(config, CategoryKind.Vod);
        var folderId = query.FolderId;

        if (string.IsNullOrEmpty(folderId))
        {
            return await GetCategoriesAsync(connection, filter, cancellationToken).ConfigureAwait(false);
        }

        if (!folderId.StartsWith(CategoryPrefix, StringComparison.Ordinal))
        {
            return new ChannelItemResult();
        }

        var (categoryId, rest) = FolderSplitter.Parse(folderId[CategoryPrefix.Length..]);
        var films = await GetFilmsAsync(connection, categoryId, filter, cancellationToken).ConfigureAwait(false);
        var split = FolderSplitter.Resolve(films, CategoryPrefix + categoryId, rest);

        if (split.Folders is not null)
        {
            return new ChannelItemResult { Items = split.Folders, TotalRecordCount = split.Folders.Count };
        }

        var items = (split.Entries ?? Enumerable.Empty<SplitEntry<XtreamVodStream>>()).Select(ToItem).ToList();
        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
    }

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (connection is null || !id.StartsWith(FilmPrefix, StringComparison.Ordinal))
        {
            return [];
        }

        // Ids look like "vod_12345.mkv".
        var rest = id[FilmPrefix.Length..];
        var dot = rest.LastIndexOf('.');
        var streamId = dot > 0 ? rest[..dot] : rest;
        var extension = dot > 0 ? rest[(dot + 1)..] : "mp4";

        var source = await _sourceBuilder.BuildAsync(
            "vod:" + streamId,
            connection.VodStreamUrl(streamId, extension),
            extension,
            isLive: false,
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

    private static ChannelItemInfo ToItem(SplitEntry<XtreamVodStream> entry)
    {
        var film = entry.Value;
        var (_, cleanedYear) = TitleCleaner.Clean(film.Name);
        var year = film.Year ?? cleanedYear;

        var item = new ChannelItemInfo
        {
            Id = FilmPrefix + film.StreamId + "." + film.Extension,
            Name = entry.Name,
            ImageUrl = film.Poster,
            Type = ChannelItemType.Media,
            MediaType = ChannelMediaType.Video,
            ContentType = ChannelMediaContentType.Movie,
            IsLiveStream = false,
            CommunityRating = film.Rating,
            ProductionYear = year,
            PremiereDate = year is int y ? new DateTime(y, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
            DateCreated = film.Added,
        };

        if (film.TmdbId is not null)
        {
            item.ProviderIds["Tmdb"] = film.TmdbId;
        }

        return item;
    }

    private async Task<ChannelItemResult> GetCategoriesAsync(XtreamConnection connection, CategoryFilter filter, CancellationToken cancellationToken)
    {
        var categories = await _client.GetVodCategoriesAsync(connection, cancellationToken).ConfigureAwait(false);

        var items = categories
            .Where(filter.Shows)
            .Select(c => new ChannelItemInfo
            {
                Id = CategoryPrefix + c.Id,
                Name = c.Name,
                Type = ChannelItemType.Folder,
                FolderType = ChannelFolderType.Container,
            })
            .ToList();

        _logger.LogInformation("Xtream TV: listed {Count} of {Total} film categories", items.Count, categories.Count);
        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
    }

    private async Task<List<SplitEntry<XtreamVodStream>>> GetFilmsAsync(XtreamConnection connection, string categoryId, CategoryFilter filter, CancellationToken cancellationToken)
    {
        var streams = await _client.GetVodStreamsAsync(connection, categoryId, cancellationToken).ConfigureAwait(false);
        return streams
            .Where(s => filter.ShowsItem(s.Name, s.IsAdult))
            .Select(s =>
            {
                var (name, _) = TitleCleaner.Clean(s.Name);
                return new SplitEntry<XtreamVodStream>(s, name, TitleCleaner.Letter(name), s.Added);
            })
            .ToList();
    }
}
