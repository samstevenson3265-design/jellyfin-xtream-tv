using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Xtream;

/// <summary>
/// A category from the provider.
/// </summary>
/// <param name="Id">The category id.</param>
/// <param name="Name">The category name.</param>
public record XtreamCategory(string Id, string Name);

/// <summary>
/// A live channel from the provider.
/// </summary>
/// <param name="StreamId">The stream id.</param>
/// <param name="Name">The channel name.</param>
/// <param name="Icon">The logo URL, if any.</param>
/// <param name="Number">The provider's channel number, if any.</param>
/// <param name="IsAdult">Whether the provider marks it as adult.</param>
/// <param name="EpgChannelId">The guide id, if any.</param>
/// <param name="CategoryId">The category id, when the whole list is fetched at once.</param>
public record XtreamLiveStream(string StreamId, string Name, string? Icon, int? Number, bool IsAdult, string? EpgChannelId, string? CategoryId = null);

/// <summary>
/// One programme from the provider's guide.
/// </summary>
/// <param name="Title">The title as the provider gives it.</param>
/// <param name="Description">The description, if any.</param>
/// <param name="StartUtc">When it starts.</param>
/// <param name="EndUtc">When it ends.</param>
public record XtreamListing(string Title, string? Description, DateTime StartUtc, DateTime EndUtc);

/// <summary>
/// A film from the provider.
/// </summary>
/// <param name="StreamId">The stream id.</param>
/// <param name="Name">The name as the provider gives it.</param>
/// <param name="Poster">The poster URL, if any.</param>
/// <param name="Extension">The file extension, e.g. "mkv".</param>
/// <param name="Rating">The rating out of 10, if any.</param>
/// <param name="Year">The release year, if given separately.</param>
/// <param name="Added">When the provider added it.</param>
/// <param name="TmdbId">The TMDb id, if given.</param>
/// <param name="IsAdult">Whether the provider marks it as adult.</param>
public record XtreamVodStream(string StreamId, string Name, string? Poster, string Extension, float? Rating, int? Year, DateTime? Added, string? TmdbId, bool IsAdult);

/// <summary>
/// A series from the provider.
/// </summary>
/// <param name="SeriesId">The series id.</param>
/// <param name="Name">The name as the provider gives it.</param>
/// <param name="Cover">The cover URL, if any.</param>
/// <param name="Plot">The plot, if any.</param>
/// <param name="Rating">The rating out of 10, if any.</param>
/// <param name="Year">The first-aired year, if any.</param>
/// <param name="Updated">When the provider last changed it.</param>
/// <param name="Genres">The genres.</param>
/// <param name="TmdbId">The TMDb id, if given.</param>
/// <param name="IsAdult">Whether the provider marks it as adult.</param>
public record XtreamSeries(string SeriesId, string Name, string? Cover, string? Plot, float? Rating, int? Year, DateTime? Updated, string[] Genres, string? TmdbId, bool IsAdult);

/// <summary>
/// One season of a series.
/// </summary>
/// <param name="Number">The season number.</param>
/// <param name="Name">The season name.</param>
/// <param name="Cover">The season cover, if any.</param>
/// <param name="Overview">The season overview, if any.</param>
/// <param name="Episodes">The episodes, in order.</param>
/// <param name="SeriesName">The series name, if the provider gives it.</param>
public record XtreamSeason(int Number, string Name, string? Cover, string? Overview, IReadOnlyList<XtreamEpisode> Episodes, string? SeriesName);

/// <summary>
/// One episode.
/// </summary>
/// <param name="Id">The episode stream id.</param>
/// <param name="Title">The title.</param>
/// <param name="Season">The season number.</param>
/// <param name="Number">The episode number, if any.</param>
/// <param name="Extension">The file extension.</param>
/// <param name="Image">A still, if any.</param>
/// <param name="Plot">The plot, if any.</param>
/// <param name="RunTimeTicks">The running time, if known.</param>
/// <param name="Rating">The rating, if any.</param>
/// <param name="Aired">When it first aired, if known.</param>
public record XtreamEpisode(string Id, string Title, int Season, int? Number, string Extension, string? Image, string? Plot, long? RunTimeTicks, float? Rating, DateTime? Aired);

/// <summary>
/// Talks to the Xtream player API. Lists are kept for a few minutes so browsing doesn't repeat requests.
/// </summary>
public sealed class XtreamClient
{
    private static readonly TimeSpan _listCacheTime = TimeSpan.FromMinutes(10);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<XtreamClient> _logger;
    private readonly ConcurrentDictionary<string, (DateTime Time, object Value)> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamClient"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public XtreamClient(IHttpClientFactory httpClientFactory, ILogger<XtreamClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Gets the live TV categories, in the provider's order.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The categories.</returns>
    public Task<IReadOnlyList<XtreamCategory>> GetLiveCategoriesAsync(XtreamConnection connection, CancellationToken cancellationToken)
        => GetCategoriesAsync(connection, "get_live_categories", cancellationToken);

    /// <summary>
    /// Gets the film categories, in the provider's order.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The categories.</returns>
    public Task<IReadOnlyList<XtreamCategory>> GetVodCategoriesAsync(XtreamConnection connection, CancellationToken cancellationToken)
        => GetCategoriesAsync(connection, "get_vod_categories", cancellationToken);

    /// <summary>
    /// Gets the live channels in one category.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="categoryId">The category id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The channels.</returns>
    public Task<IReadOnlyList<XtreamLiveStream>> GetLiveStreamsAsync(XtreamConnection connection, string categoryId, CancellationToken cancellationToken)
    {
        return GetCachedAsync<IReadOnlyList<XtreamLiveStream>>(connection, "live_streams:" + categoryId, async () =>
        {
            var result = new List<XtreamLiveStream>();
            using var doc = await GetJsonAsync(connection.ApiUrl("get_live_streams", "category_id", categoryId), cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var streamId = JsonRead.String(element, "stream_id");
                var name = JsonRead.String(element, "name");
                if (string.IsNullOrWhiteSpace(streamId) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                result.Add(new XtreamLiveStream(
                    streamId,
                    name.Trim(),
                    CleanUrl(JsonRead.String(element, "stream_icon")),
                    JsonRead.Int(element, "num"),
                    JsonRead.Flag(element, "is_adult"),
                    JsonRead.String(element, "epg_channel_id")));
            }

            return result;
        });
    }

    /// <summary>
    /// Gets every live channel the provider has, in the provider's order, with each one's category.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>All live channels.</returns>
    public Task<IReadOnlyList<XtreamLiveStream>> GetAllLiveStreamsAsync(XtreamConnection connection, CancellationToken cancellationToken)
    {
        return GetCachedAsync<IReadOnlyList<XtreamLiveStream>>(connection, "live_streams:all", async () =>
        {
            var result = new List<XtreamLiveStream>();
            using var doc = await GetJsonAsync(connection.ApiUrl("get_live_streams"), cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var streamId = JsonRead.String(element, "stream_id");
                var name = JsonRead.String(element, "name");
                if (string.IsNullOrWhiteSpace(streamId) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                result.Add(new XtreamLiveStream(
                    streamId,
                    name.Trim(),
                    CleanUrl(JsonRead.String(element, "stream_icon")),
                    JsonRead.Int(element, "num"),
                    JsonRead.Flag(element, "is_adult"),
                    JsonRead.String(element, "epg_channel_id"),
                    JsonRead.String(element, "category_id")));
            }

            return result;
        });
    }

    /// <summary>
    /// Gets everything the provider's guide has for one channel (usually about a week either side of today).
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="streamId">The channel's stream id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The programmes, in time order.</returns>
    public async Task<IReadOnlyList<XtreamListing>> GetGuideListingsAsync(XtreamConnection connection, string streamId, CancellationToken cancellationToken)
    {
        var result = new List<XtreamListing>();
        using var doc = await GetJsonAsync(connection.ApiUrl("get_simple_data_table", "stream_id", streamId), cancellationToken).ConfigureAwait(false);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("epg_listings", out var listings)
            || listings.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var element in listings.EnumerateArray())
        {
            if (!long.TryParse(JsonRead.String(element, "start_timestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
                || !long.TryParse(JsonRead.String(element, "stop_timestamp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stop)
                || stop <= start)
            {
                continue;
            }

            var title = DecodeGuideText(JsonRead.String(element, "title"));
            if (string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            result.Add(new XtreamListing(
                title.Trim(),
                DecodeGuideText(JsonRead.String(element, "description"))?.Trim(),
                DateTimeOffset.FromUnixTimeSeconds(start).UtcDateTime,
                DateTimeOffset.FromUnixTimeSeconds(stop).UtcDateTime));
        }

        result.Sort((a, b) => a.StartUtc.CompareTo(b.StartUtc));
        return result;
    }

    /// <summary>
    /// Gets the films in one category.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="categoryId">The category id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The films, in the provider's order.</returns>
    public Task<IReadOnlyList<XtreamVodStream>> GetVodStreamsAsync(XtreamConnection connection, string categoryId, CancellationToken cancellationToken)
    {
        return GetCachedAsync<IReadOnlyList<XtreamVodStream>>(connection, "vod_streams:" + categoryId, async () =>
        {
            var result = new List<XtreamVodStream>();
            using var doc = await GetJsonAsync(connection.ApiUrl("get_vod_streams", "category_id", categoryId), cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var streamId = JsonRead.String(element, "stream_id");
                var name = JsonRead.String(element, "name");
                if (string.IsNullOrWhiteSpace(streamId) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var extension = JsonRead.String(element, "container_extension");
                if (string.IsNullOrWhiteSpace(extension) || extension.Length > 5)
                {
                    extension = "mp4";
                }

                float? rating = null;
                if (float.TryParse(JsonRead.String(element, "rating"), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0 && r <= 10)
                {
                    rating = r;
                }

                DateTime? added = null;
                if (long.TryParse(JsonRead.String(element, "added"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var addedSeconds) && addedSeconds > 0)
                {
                    added = DateTimeOffset.FromUnixTimeSeconds(addedSeconds).UtcDateTime;
                }

                var year = JsonRead.Int(element, "year");
                if (year is < 1900 or > 2100)
                {
                    year = null;
                }

                var tmdb = JsonRead.String(element, "tmdb") ?? JsonRead.String(element, "tmdb_id");
                if (string.IsNullOrWhiteSpace(tmdb) || tmdb == "0")
                {
                    tmdb = null;
                }

                result.Add(new XtreamVodStream(
                    streamId,
                    name.Trim(),
                    CleanUrl(JsonRead.String(element, "stream_icon")),
                    extension.Trim().ToLowerInvariant(),
                    rating,
                    year,
                    added,
                    tmdb,
                    JsonRead.Flag(element, "is_adult")));
            }

            return result;
        });
    }

    /// <summary>
    /// Gets the series categories, in the provider's order.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The categories.</returns>
    public Task<IReadOnlyList<XtreamCategory>> GetSeriesCategoriesAsync(XtreamConnection connection, CancellationToken cancellationToken)
        => GetCategoriesAsync(connection, "get_series_categories", cancellationToken);

    /// <summary>
    /// Gets the series in one category.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="categoryId">The category id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The series, in the provider's order.</returns>
    public Task<IReadOnlyList<XtreamSeries>> GetSeriesAsync(XtreamConnection connection, string categoryId, CancellationToken cancellationToken)
    {
        return GetCachedAsync<IReadOnlyList<XtreamSeries>>(connection, "series:" + categoryId, async () =>
        {
            var result = new List<XtreamSeries>();
            using var doc = await GetJsonAsync(connection.ApiUrl("get_series", "category_id", categoryId), cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var seriesId = JsonRead.String(element, "series_id");
                var name = JsonRead.String(element, "name");
                if (string.IsNullOrWhiteSpace(seriesId) || string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                float? rating = null;
                if (float.TryParse(JsonRead.String(element, "rating"), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0 && r <= 10)
                {
                    rating = r;
                }

                DateTime? updated = null;
                if (long.TryParse(JsonRead.String(element, "last_modified"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var modified) && modified > 0)
                {
                    updated = DateTimeOffset.FromUnixTimeSeconds(modified).UtcDateTime;
                }

                int? year = null;
                var release = JsonRead.String(element, "releaseDate") ?? JsonRead.String(element, "release_date");
                if (release is { Length: >= 4 } && int.TryParse(release[..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) && y is >= 1900 and <= 2100)
                {
                    year = y;
                }

                var genres = (JsonRead.String(element, "genre") ?? string.Empty)
                    .Split(new[] { ',', '/', '&' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                var tmdb = JsonRead.String(element, "tmdb") ?? JsonRead.String(element, "tmdb_id");
                if (string.IsNullOrWhiteSpace(tmdb) || tmdb == "0")
                {
                    tmdb = null;
                }

                result.Add(new XtreamSeries(
                    seriesId,
                    name.Trim(),
                    CleanUrl(JsonRead.String(element, "cover")),
                    JsonRead.String(element, "plot")?.Trim(),
                    rating,
                    year,
                    updated,
                    genres,
                    tmdb,
                    JsonRead.Flag(element, "is_adult")));
            }

            return result;
        });
    }

    /// <summary>
    /// Gets a series' seasons and episodes.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="seriesId">The series id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The seasons, each with its episodes, in order.</returns>
    public Task<IReadOnlyList<XtreamSeason>> GetSeriesInfoAsync(XtreamConnection connection, string seriesId, CancellationToken cancellationToken)
    {
        return GetCachedAsync<IReadOnlyList<XtreamSeason>>(connection, "series_info:" + seriesId, async () =>
        {
            using var doc = await GetJsonAsync(connection.ApiUrl("get_series_info", "series_id", seriesId), cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Array.Empty<XtreamSeason>();
            }

            string? seriesName = null;
            if (root.TryGetProperty("info", out var seriesInfo))
            {
                var rawName = JsonRead.String(seriesInfo, "name");
                if (!string.IsNullOrWhiteSpace(rawName))
                {
                    seriesName = TitleCleaner.Clean(rawName).Name;
                }
            }

            // Season covers and names, if the provider gives them.
            var seasonInfo = new Dictionary<int, (string? Name, string? Cover, string? Overview)>();
            if (root.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Array)
            {
                foreach (var season in seasons.EnumerateArray())
                {
                    var number = JsonRead.Int(season, "season_number");
                    if (number is not null)
                    {
                        seasonInfo[number.Value] = (
                            JsonRead.String(season, "name"),
                            CleanUrl(JsonRead.String(season, "cover_big")) ?? CleanUrl(JsonRead.String(season, "cover")),
                            JsonRead.String(season, "overview"));
                    }
                }
            }

            // Episodes come either as { "1": [...], "2": [...] } or as [[...], [...]].
            var episodesBySeason = new SortedDictionary<int, List<XtreamEpisode>>();
            if (root.TryGetProperty("episodes", out var episodes))
            {
                IEnumerable<JsonElement> groups = episodes.ValueKind switch
                {
                    JsonValueKind.Object => episodes.EnumerateObject().Select(p => p.Value),
                    JsonValueKind.Array => episodes.EnumerateArray(),
                    _ => [],
                };

                foreach (var group in groups)
                {
                    if (group.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var episode in group.EnumerateArray())
                    {
                        var parsed = ParseEpisode(episode);
                        if (parsed is null)
                        {
                            continue;
                        }

                        if (!episodesBySeason.TryGetValue(parsed.Season, out var list))
                        {
                            list = [];
                            episodesBySeason[parsed.Season] = list;
                        }

                        list.Add(parsed);
                    }
                }
            }

            var result = new List<XtreamSeason>();
            foreach (var (number, list) in episodesBySeason)
            {
                seasonInfo.TryGetValue(number, out var info);
                result.Add(new XtreamSeason(
                    number,
                    string.IsNullOrWhiteSpace(info.Name) ? "Season " + number.ToString(CultureInfo.InvariantCulture) : info.Name.Trim(),
                    info.Cover,
                    info.Overview,
                    list.OrderBy(e => e.Number ?? int.MaxValue).ToList(),
                    seriesName));
            }

            return result;
        });
    }

    private static XtreamEpisode? ParseEpisode(JsonElement episode)
    {
        var id = JsonRead.String(episode, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var extension = JsonRead.String(episode, "container_extension");
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 5)
        {
            extension = "mp4";
        }

        episode.TryGetProperty("info", out var info);
        var season = JsonRead.Int(episode, "season") ?? JsonRead.Int(info, "season") ?? 1;

        long? runTimeTicks = null;
        if (JsonRead.Int(info, "duration_secs") is int seconds && seconds > 0)
        {
            runTimeTicks = TimeSpan.FromSeconds(seconds).Ticks;
        }

        float? rating = null;
        if (float.TryParse(JsonRead.String(info, "rating"), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) && r > 0 && r <= 10)
        {
            rating = r;
        }

        DateTime? aired = null;
        var release = JsonRead.String(info, "releasedate") ?? JsonRead.String(info, "air_date");
        if (DateTime.TryParse(release, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date))
        {
            aired = date;
        }

        return new XtreamEpisode(
            id,
            JsonRead.String(episode, "title")?.Trim() ?? "Episode",
            season,
            JsonRead.Int(episode, "episode_num"),
            extension.Trim().ToLowerInvariant(),
            CleanUrl(JsonRead.String(info, "movie_image")),
            JsonRead.String(info, "plot")?.Trim(),
            runTimeTicks,
            rating,
            aired);
    }

    private static string? DecodeGuideText(string? value)
    {
        // Most providers send guide text base64-encoded; a few send it plain.
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var buffer = new byte[value.Length];
        if (Convert.TryFromBase64String(value, buffer, out var length))
        {
            try
            {
                return new System.Text.UTF8Encoding(false, true).GetString(buffer, 0, length);
            }
            catch (ArgumentException)
            {
                return value;
            }
        }

        return value;
    }

    private static string? CleanUrl(string? url)
    {
        return !string.IsNullOrWhiteSpace(url) && Uri.IsWellFormedUriString(url, UriKind.Absolute) ? url : null;
    }

    private Task<IReadOnlyList<XtreamCategory>> GetCategoriesAsync(XtreamConnection connection, string action, CancellationToken cancellationToken)
    {
        return GetCachedAsync<IReadOnlyList<XtreamCategory>>(connection, action, async () =>
        {
            var result = new List<XtreamCategory>();
            using var doc = await GetJsonAsync(connection.ApiUrl(action), cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var element in doc.RootElement.EnumerateArray())
            {
                var id = JsonRead.String(element, "category_id");
                var name = JsonRead.String(element, "category_name");
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                {
                    result.Add(new XtreamCategory(id, name.Trim()));
                }
            }

            return result;
        });
    }

    private async Task<T> GetCachedAsync<T>(XtreamConnection connection, string key, Func<Task<T>> load)
        where T : class
    {
        var fullKey = connection.CacheKey() + "|" + key;
        if (_cache.TryGetValue(fullKey, out var entry) && DateTime.UtcNow - entry.Time < _listCacheTime && entry.Value is T cached)
        {
            return cached;
        }

        var value = await load().ConfigureAwait(false);
        _cache[fullKey] = (DateTime.UtcNow, value);
        return value;
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient(NamedClient.Default);
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                return await JsonDocument.ParseAsync(stream, default, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            // The provider wants us to slow down; the caller waits and tries again.
            _logger.LogDebug("Xtream TV: provider asked us to slow down ({Action})", ActionOf(url));
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            _logger.LogError(ex, "Xtream TV: request failed ({Action})", ActionOf(url));
            throw;
        }
    }

    private static string ActionOf(string url)
    {
        // Log the action only, never the full URL (it contains the password).
        var queryStart = url.IndexOf("&action=", StringComparison.Ordinal);
        return queryStart >= 0 ? url[(queryStart + 1)..] : "login";
    }
}
