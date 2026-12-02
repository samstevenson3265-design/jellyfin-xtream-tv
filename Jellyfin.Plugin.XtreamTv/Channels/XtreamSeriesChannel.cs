using System;
using System.Collections.Generic;
using System.Globalization;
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
/// The provider's series, kept in their own "Xtream Series" section, apart from the local Shows library.
/// Categories → series → seasons → episodes, each loaded only when opened.
/// </summary>
public class XtreamSeriesChannel : IChannel, IRequiresMediaInfoCallback, IDisableMediaSourceDisplay
{
    /// <summary>The section name, also used to find it in Jellyfin.</summary>
    public const string ChannelName = "Xtream Series";

    private const string CategoryPrefix = "sercat_";
    private const string SeriesPrefix = "ser_";
    private const string SeasonPrefix = "sea_";
    private const string EpisodePrefix = "epi_";
    private const string OldEpisodePrefix = "ep_";

    private readonly XtreamClient _client;
    private readonly StreamSourceBuilder _sourceBuilder;
    private readonly ILogger<XtreamSeriesChannel> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamSeriesChannel"/> class.
    /// </summary>
    /// <param name="client">The Xtream API client.</param>
    /// <param name="sourceBuilder">Builds playable media sources.</param>
    /// <param name="logger">Logger.</param>
    public XtreamSeriesChannel(XtreamClient client, StreamSourceBuilder sourceBuilder, ILogger<XtreamSeriesChannel> logger)
    {
        _client = client;
        _sourceBuilder = sourceBuilder;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => ChannelName;

    /// <inheritdoc />
    public string Description => "Series from your Xtream provider, kept apart from your own Shows library.";

    /// <inheritdoc />
    public string DataVersion
    {
        get
        {
            var config = Plugin.Instance?.Configuration;
            var connection = XtreamConnection.FromConfiguration(config);
            return (connection?.CacheKey() ?? "none") + "|" + CategoryFilter.For(config, CategoryKind.Series).Version() + "|v2";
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
            ContentTypes = [ChannelMediaContentType.Episode],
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

        var filter = CategoryFilter.For(config, CategoryKind.Series);
        var folderId = query.FolderId;

        if (string.IsNullOrEmpty(folderId))
        {
            return await GetCategoriesAsync(connection, filter, cancellationToken).ConfigureAwait(false);
        }

        if (folderId.StartsWith(CategoryPrefix, StringComparison.Ordinal))
        {
            var (categoryId, rest) = FolderSplitter.Parse(folderId[CategoryPrefix.Length..]);
            var series = await GetSeriesListAsync(connection, categoryId, filter, cancellationToken).ConfigureAwait(false);
            var split = FolderSplitter.Resolve(series, CategoryPrefix + categoryId, rest);
            if (split.Folders is not null)
            {
                return Result(split.Folders);
            }

            return Result((split.Entries ?? Enumerable.Empty<SplitEntry<XtreamSeries>>()).Select(ToSeriesFolder).ToList());
        }

        if (folderId.StartsWith(SeriesPrefix, StringComparison.Ordinal))
        {
            var seriesId = folderId[SeriesPrefix.Length..];
            var seasons = await _client.GetSeriesInfoAsync(connection, seriesId, cancellationToken).ConfigureAwait(false);
            return Result(seasons.Select(s => new ChannelItemInfo
            {
                Id = SeasonPrefix + seriesId + "_" + s.Number.ToString(CultureInfo.InvariantCulture),
                Name = s.Name,
                ImageUrl = s.Cover,
                Overview = s.Overview,
                IndexNumber = s.Number,
                SeriesName = s.SeriesName,
                Type = ChannelItemType.Folder,
                FolderType = ChannelFolderType.Season,
            }).ToList());
        }

        if (folderId.StartsWith(SeasonPrefix, StringComparison.Ordinal))
        {
            var rest = folderId[SeasonPrefix.Length..];
            var underscore = rest.LastIndexOf('_');
            if (underscore <= 0 || !int.TryParse(rest[(underscore + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var seasonNumber))
            {
                return new ChannelItemResult();
            }

            var seriesId = rest[..underscore];
            var seasons = await _client.GetSeriesInfoAsync(connection, seriesId, cancellationToken).ConfigureAwait(false);
            var season = seasons.FirstOrDefault(s => s.Number == seasonNumber);
            if (season is null)
            {
                return new ChannelItemResult();
            }

            return Result(season.Episodes.Select(e => new ChannelItemInfo
            {
                Id = EpisodePrefix + e.Id + "." + e.Extension,
                Name = TitleCleaner.CleanEpisodeTitle(e.Title, e.Number),
                ImageUrl = e.Image,
                Overview = e.Plot,
                IndexNumber = e.Number,
                ParentIndexNumber = season.Number,
                SeriesName = season.SeriesName,
                RunTimeTicks = e.RunTimeTicks,
                CommunityRating = e.Rating,
                PremiereDate = e.Aired,
                Type = ChannelItemType.Media,
                MediaType = ChannelMediaType.Video,
                ContentType = ChannelMediaContentType.Episode,
                IsLiveStream = false,
            }).ToList());
        }

        return new ChannelItemResult();
    }

    /// <inheritdoc />
    public async Task<IEnumerable<MediaSourceInfo>> GetChannelItemMediaInfo(string id, CancellationToken cancellationToken)
    {
        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (connection is null)
        {
            return [];
        }

        // Ids look like "epi_12345.mkv" ("ep_" in version 0.5.0).
        string rest;
        if (id.StartsWith(EpisodePrefix, StringComparison.Ordinal))
        {
            rest = id[EpisodePrefix.Length..];
        }
        else if (id.StartsWith(OldEpisodePrefix, StringComparison.Ordinal))
        {
            rest = id[OldEpisodePrefix.Length..];
        }
        else
        {
            return [];
        }

        var dot = rest.LastIndexOf('.');
        var episodeId = dot > 0 ? rest[..dot] : rest;
        var extension = dot > 0 ? rest[(dot + 1)..] : "mp4";

        var source = await _sourceBuilder.BuildAsync(
            "ep:" + episodeId,
            connection.SeriesStreamUrl(episodeId, extension),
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

    private static ChannelItemResult Result(List<ChannelItemInfo> items)
    {
        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
    }

    private static ChannelItemInfo ToSeriesFolder(SplitEntry<XtreamSeries> entry)
    {
        var series = entry.Value;
        var (_, cleanedYear) = TitleCleaner.Clean(series.Name);
        var year = series.Year ?? cleanedYear;

        var item = new ChannelItemInfo
        {
            Id = SeriesPrefix + series.SeriesId,
            Name = entry.Name,
            ImageUrl = series.Cover,
            Overview = series.Plot,
            CommunityRating = series.Rating,
            ProductionYear = year,
            PremiereDate = year is int y ? new DateTime(y, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
            DateCreated = series.Updated,
            Genres = series.Genres.ToList(),
            Type = ChannelItemType.Folder,
            FolderType = ChannelFolderType.Series,
        };

        if (series.TmdbId is not null)
        {
            item.ProviderIds["Tmdb"] = series.TmdbId;
        }

        return item;
    }

    private async Task<ChannelItemResult> GetCategoriesAsync(XtreamConnection connection, CategoryFilter filter, CancellationToken cancellationToken)
    {
        var categories = await _client.GetSeriesCategoriesAsync(connection, cancellationToken).ConfigureAwait(false);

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

        _logger.LogInformation("Xtream TV: listed {Count} of {Total} series categories", items.Count, categories.Count);
        return Result(items);
    }

    private async Task<List<SplitEntry<XtreamSeries>>> GetSeriesListAsync(XtreamConnection connection, string categoryId, CategoryFilter filter, CancellationToken cancellationToken)
    {
        var series = await _client.GetSeriesAsync(connection, categoryId, cancellationToken).ConfigureAwait(false);
        return series
            .Where(s => filter.ShowsItem(s.Name, s.IsAdult))
            .Select(s =>
            {
                var (name, _) = TitleCleaner.Clean(s.Name);
                return new SplitEntry<XtreamSeries>(s, name, TitleCleaner.Letter(name), s.Updated);
            })
            .ToList();
    }
}
