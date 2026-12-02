using System;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
        var config = Plugin.Instance?.Configuration;
        if (config is null
            || string.IsNullOrWhiteSpace(config.BaseUrl)
            || string.IsNullOrWhiteSpace(config.Username)
            || string.IsNullOrWhiteSpace(config.Password))
        {
            return new ConnectionTestResult(false, "Fill in the server address, username and password, then press Save.");
        }

        var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
        if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = "http://" + baseUrl;
        }

        var url = string.Format(
            CultureInfo.InvariantCulture,
            "{0}/player_api.php?username={1}&password={2}",
            baseUrl,
            Uri.EscapeDataString(config.Username.Trim()),
            Uri.EscapeDataString(config.Password.Trim()));

        try
        {
            var client = _httpClientFactory.CreateClient(NamedClient.Default);
            client.Timeout = TimeSpan.FromSeconds(20);

            using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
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

            var auth = ReadString(userInfo, "auth");
            if (auth != "1")
            {
                return new ConnectionTestResult(false, "Login refused. Check the username and password.");
            }

            var status = ReadString(userInfo, "status") ?? "unknown";
            var maxConnections = ReadString(userInfo, "max_connections") ?? "?";
            var activeConnections = ReadString(userInfo, "active_cons") ?? "?";
            var expiry = "no expiry date given";
            var expRaw = ReadString(userInfo, "exp_date");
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

    private static string? ReadString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => null
        };
    }
}

/// <summary>
/// Result of a connection test.
/// </summary>
/// <param name="Success">Whether the login worked.</param>
/// <param name="Message">A message for the settings page.</param>
public record ConnectionTestResult(bool Success, string Message);
