using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Xtream;
using MediaBrowser.Common.Api;
using MediaBrowser.Common.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Api;

/// <summary>
/// Admin-only endpoints for the Xtream TV settings page.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("XtreamTv")]
public class XtreamTvController : ControllerBase
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly XtreamClient _xtreamClient;
    private readonly ILogger<XtreamTvController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamTvController"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="xtreamClient">The Xtream API client.</param>
    /// <param name="logger">Logger.</param>
    public XtreamTvController(IHttpClientFactory httpClientFactory, XtreamClient xtreamClient, ILogger<XtreamTvController> logger)
    {
        _httpClientFactory = httpClientFactory;
        _xtreamClient = xtreamClient;
        _logger = logger;
    }

    /// <summary>
    /// Lists the provider's categories for the settings page, with whether each is currently switched off.
    /// </summary>
    /// <param name="kind">"live", "vod" or "series".</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The categories.</returns>
    [HttpGet("Categories")]
    public async Task<ActionResult<List<CategoryChoice>>> GetCategories([FromQuery] string kind, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        var connection = XtreamConnection.FromConfiguration(config);
        if (connection is null)
        {
            return new List<CategoryChoice>();
        }

        try
        {
            IReadOnlyList<XtreamCategory> categories;
            string[]? hiddenIds;
            switch (kind?.ToLowerInvariant())
            {
                case "vod":
                    categories = await _xtreamClient.GetVodCategoriesAsync(connection, cancellationToken).ConfigureAwait(false);
                    hiddenIds = config?.HiddenVodCategories;
                    break;
                case "series":
                    categories = await _xtreamClient.GetSeriesCategoriesAsync(connection, cancellationToken).ConfigureAwait(false);
                    hiddenIds = config?.HiddenSeriesCategories;
                    break;
                default:
                    categories = await _xtreamClient.GetLiveCategoriesAsync(connection, cancellationToken).ConfigureAwait(false);
                    hiddenIds = config?.HiddenLiveCategories;
                    break;
            }

            var hidden = new HashSet<string>(hiddenIds ?? [], StringComparer.Ordinal);
            return categories
                .Select(c => new CategoryChoice(c.Id, c.Name, hidden.Contains(c.Id), AdultFilter.IsAdultName(c.Name)))
                .ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            return StatusCode(502, "Couldn't load categories from the provider.");
        }
    }

    /// <summary>
    /// Logs in to the Xtream provider with the saved settings and reports the account status.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result of the test.</returns>
    [HttpPost("TestConnection")]
    public async Task<ActionResult<ConnectionTestResult>> TestConnection(CancellationToken cancellationToken)
    {
        var connection = XtreamConnection.FromConfiguration(Plugin.Instance?.Configuration);
        if (connection is null)
        {
            return new ConnectionTestResult(false, "Fill in the server address, username and password, then press Save.");
        }

        try
        {
            var client = _httpClientFactory.CreateClient(NamedClient.Default);
            client.Timeout = TimeSpan.FromSeconds(20);

            using var response = await client.GetAsync(connection.ApiUrl(), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new ConnectionTestResult(false, $"The server answered with HTTP {(int)response.StatusCode}. Check the server address.");
            }

            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);

            if (!doc.RootElement.TryGetProperty("user_info", out var userInfo)
                || userInfo.ValueKind != JsonValueKind.Object)
            {
                return new ConnectionTestResult(false, "The server replied, but not like an Xtream server. Check the address.");
            }

            if (JsonRead.String(userInfo, "auth") != "1")
            {
                return new ConnectionTestResult(false, "Login refused. Check the username and password.");
            }

            var status = JsonRead.String(userInfo, "status") ?? "unknown";
            var maxConnections = JsonRead.String(userInfo, "max_connections") ?? "?";
            var activeConnections = JsonRead.String(userInfo, "active_cons") ?? "?";
            var expiry = "no expiry date given";
            var expRaw = JsonRead.String(userInfo, "exp_date");
            if (long.TryParse(expRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expSeconds) && expSeconds > 0)
            {
                expiry = "expires " + DateTimeOffset.FromUnixTimeSeconds(expSeconds).ToString("d MMM yyyy", CultureInfo.InvariantCulture);
            }

            return new ConnectionTestResult(
                true,
                $"Connected. Account {status}, {expiry}, {activeConnections} of {maxConnections} connections in use.");
        }
        catch (TaskCanceledException)
        {
            return new ConnectionTestResult(false, "The server took too long to answer (20 seconds).");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Xtream TV: connection test failed");
            return new ConnectionTestResult(false, "Couldn't reach the server: " + ex.Message);
        }
        catch (JsonException)
        {
            return new ConnectionTestResult(false, "The server replied with something that isn't valid Xtream data.");
        }
    }
}

/// <summary>
/// Result of a connection test.
/// </summary>
/// <param name="Success">Whether the login worked.</param>
/// <param name="Message">A message for the settings page.</param>
public record ConnectionTestResult(bool Success, string Message);

/// <summary>
/// A category as shown on the settings page.
/// </summary>
/// <param name="Id">The category id.</param>
/// <param name="Name">The category name.</param>
/// <param name="Hidden">Whether the user has switched it off.</param>
/// <param name="LooksAdult">Whether the adult filter hides it anyway.</param>
public record CategoryChoice(string Id, string Name, bool Hidden, bool LooksAdult);
