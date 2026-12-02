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
/// The provider's films, kept in their own "Xtream Films" section, apart from the local Movies library.
/// </summary>
/// <remarks>
/// Jellyfin adds every item in a folder to its database the first time the folder is opened, which
/// takes a moment per item. Big categories are therefore split into "Recently added" and A–Z folders
/// so every folder opens quickly.
/// </remarks>
public class XtreamFilmsChannel : IChannel, IRequiresMediaInfoCallback, IDisableMediaSourceDisplay
{
    private const string CategoryPrefix = "vodcat_";
    private const string RecentSuffix = "~new";
    private const string LetterSuffix = "~az~";
    private const string FilmPrefix = "vod_";
    private const int SplitAbove = 150;
    private const int RecentCount = 60;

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
    public string Name => "Xtream Films";

    /// <inheritdoc />
    public string Description => "Films from your Xtream provider, kept apart from your own Movies library.";

    /// <inheritdoc />
    public string DataVersion
    {
        get
        {
            var config = Plugin.Instance?.Configuration;
            var connection = XtreamConnection.FromConfiguration(config);
            return (connection?.CacheKey() ?? "none") + "|" + CategoryFilter.For(config, CategoryKind.Vod).Version() + "|v1";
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

        var rest = folderId[CategoryPrefix.Length..];
        var films = await GetFilmsAsync(connection, CategoryIdOf(rest), filter, cancellationToken).ConfigureAwait(false);

        if (rest.EndsWith(RecentSuffix, StringComparison.Ordinal))
        {
            var recent = films
                .OrderByDescending(f => f.Stream.Added ?? DateTime.MinValue)
                .Take(RecentCount);
            return ToResult(recent);
        }

        var letterAt = rest.IndexOf(LetterSuffix, StringComparison.Ordinal);
        if (letterAt >= 0)
        {
            var letter = rest[(letterAt + LetterSuffix.Length)..];
            return ToResult(films.Where(f => f.Letter == letter).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase));
        }

        // A whole category: small ones are listed directly, big ones are split up.
        if (films.Count <= SplitAbove)
        {
            return ToResult(films);
        }

        var categoryId = CategoryIdOf(rest);
        var folders = new List<ChannelItemInfo>
        {
            new()
            {
                Id = CategoryPrefix + categoryId + RecentSuffix,
                Name = "Recently added",
                Type = ChannelItemType.Folder,
                FolderType = ChannelFolderType.Container,
            }
        };

        folders.AddRange(films
            .GroupBy(f => f.Letter)
            .OrderBy(g => g.Key == "#" ? "0" : g.Key, StringComparer.Ordinal)
            .Select(g => new ChannelItemInfo
            {
                Id = CategoryPrefix + categoryId + LetterSuffix + g.Key,
                Name = string.Format(CultureInfo.InvariantCulture, "{0}  ({1})", g.Key == "#" ? "0–9" : g.Key, g.Count()),
                Type = ChannelItemType.Folder,
                FolderType = ChannelFolderType.Container,
            }));

        return new ChannelItemResult { Items = folders, TotalRecordCount = folders.Count };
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

    private static string CategoryIdOf(string rest)
    {
        var end = rest.IndexOf('~', StringComparison.Ordinal);
        return end >= 0 ? rest[..end] : rest;
    }

    private static ChannelItemResult ToResult(IEnumerable<Film> films)
    {
        var items = films.Select(f =>
        {
            var item = new ChannelItemInfo
            {
                Id = FilmPrefix + f.Stream.StreamId + "." + f.Stream.Extension,
                Name = f.Name,
                ImageUrl = f.Stream.Poster,
                Type = ChannelItemType.Media,
                MediaType = ChannelMediaType.Video,
                ContentType = ChannelMediaContentType.Movie,
                IsLiveStream = false,
                CommunityRating = f.Stream.Rating,
                ProductionYear = f.Year,
                PremiereDate = f.Year is int y ? new DateTime(y, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
                DateCreated = f.Stream.Added,
            };

            if (f.Stream.TmdbId is not null)
            {
                item.ProviderIds["Tmdb"] = f.Stream.TmdbId;
            }

            return item;
        }).ToList();

        return new ChannelItemResult { Items = items, TotalRecordCount = items.Count };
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

    private async Task<List<Film>> GetFilmsAsync(XtreamConnection connection, string categoryId, CategoryFilter filter, CancellationToken cancellationToken)
    {
        var streams = await _client.GetVodStreamsAsync(connection, categoryId, cancellationToken).ConfigureAwait(false);
        return streams
            .Where(s => filter.ShowsItem(s.Name, s.IsAdult))
            .Select(s =>
            {
                var (name, year) = TitleCleaner.Clean(s.Name);
                return new Film(s, name, s.Year ?? year, TitleCleaner.Letter(name));
            })
            .ToList();
    }

    private sealed record Film(XtreamVodStream Stream, string Name, int? Year, string Letter);
}
