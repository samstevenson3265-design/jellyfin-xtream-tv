using System;
using System.Collections.Generic;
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
public record XtreamLiveStream(string StreamId, string Name, string? Icon, int? Number, bool IsAdult);

/// <summary>
/// Talks to the Xtream player API.
/// </summary>
public sealed class XtreamClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<XtreamClient> _logger;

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
    public async Task<IReadOnlyList<XtreamCategory>> GetLiveCategoriesAsync(XtreamConnection connection, CancellationToken cancellationToken)
    {
        var result = new List<XtreamCategory>();
        using var doc = await GetJsonAsync(connection.ApiUrl("get_live_categories"), cancellationToken).ConfigureAwait(false);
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
    }

    /// <summary>
    /// Gets the live channels in one category.
    /// </summary>
    /// <param name="connection">The provider connection.</param>
    /// <param name="categoryId">The category id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The channels.</returns>
    public async Task<IReadOnlyList<XtreamLiveStream>> GetLiveStreamsAsync(XtreamConnection connection, string categoryId, CancellationToken cancellationToken)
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

            var icon = JsonRead.String(element, "stream_icon");
            if (string.IsNullOrWhiteSpace(icon) || !Uri.IsWellFormedUriString(icon, UriKind.Absolute))
            {
                icon = null;
            }

            result.Add(new XtreamLiveStream(
                streamId,
                name.Trim(),
                icon,
                JsonRead.Int(element, "num"),
                JsonRead.Flag(element, "is_adult")));
        }

        return result;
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
