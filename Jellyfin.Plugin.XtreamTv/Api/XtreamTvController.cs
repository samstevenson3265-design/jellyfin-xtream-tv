using System;
using System.Globalization;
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
    private readonly ILogger<XtreamTvController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="XtreamTvController"/> class.
    /// </summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public XtreamTvController(IHttpClientFactory httpClientFactory, ILogger<XtreamTvController> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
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
