using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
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
public record XtreamLiveStream(string StreamId, string Name, string? Icon, int? Number, bool IsAdult, string? EpgChannelId);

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
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            // Log the action only, never the full URL (it contains the password).
            var queryStart = url.IndexOf("&action=", StringComparison.Ordinal);
            var action = queryStart >= 0 ? url[(queryStart + 1)..] : "login";
            _logger.LogError(ex, "Xtream TV: request failed ({Action})", action);
            throw;
        }
    }
}
