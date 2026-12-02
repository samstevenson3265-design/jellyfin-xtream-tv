using System;
using System.Globalization;
using Jellyfin.Plugin.XtreamTv.Configuration;

namespace Jellyfin.Plugin.XtreamTv.Xtream;

/// <summary>
/// The provider address and login, tidied up, plus helpers that build Xtream URLs.
/// </summary>
public sealed class XtreamConnection
{
    private XtreamConnection(string baseUrl, string username, string password)
    {
        BaseUrl = baseUrl;
        Username = username;
        Password = password;
    }

    /// <summary>
    /// Gets the server address without a trailing slash, e.g. http://example.com:8080.
    /// </summary>
    public string BaseUrl { get; }

    /// <summary>
    /// Gets the username.
    /// </summary>
    public string Username { get; }

    /// <summary>
    /// Gets the password.
    /// </summary>
    public string Password { get; }

    /// <summary>
    /// Builds a connection from the plugin settings.
    /// </summary>
    /// <param name="config">The plugin settings.</param>
    /// <returns>The connection, or null if the settings are incomplete.</returns>
    public static XtreamConnection? FromConfiguration(PluginConfiguration? config)
    {
        if (config is null
            || string.IsNullOrWhiteSpace(config.BaseUrl)
            || string.IsNullOrWhiteSpace(config.Username)
            || string.IsNullOrWhiteSpace(config.Password))
        {
            return null;
        }

        var baseUrl = config.BaseUrl.Trim().TrimEnd('/');
        if (!baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = "http://" + baseUrl;
        }

        return new XtreamConnection(baseUrl, config.Username.Trim(), config.Password.Trim());
    }

    /// <summary>
    /// Builds a player_api.php URL.
    /// </summary>
    /// <param name="action">The API action, or null for the login/account call.</param>
    /// <param name="paramName">An optional extra parameter name.</param>
    /// <param name="paramValue">The extra parameter's value.</param>
    /// <returns>The URL.</returns>
    public string ApiUrl(string? action = null, string? paramName = null, string? paramValue = null)
    {
        var url = string.Format(
            CultureInfo.InvariantCulture,
            "{0}/player_api.php?username={1}&password={2}",
            BaseUrl,
            Uri.EscapeDataString(Username),
            Uri.EscapeDataString(Password));

        if (!string.IsNullOrEmpty(action))
        {
            url += "&action=" + Uri.EscapeDataString(action);
        }

        if (!string.IsNullOrEmpty(paramName) && paramValue is not null)
        {
            url += "&" + Uri.EscapeDataString(paramName) + "=" + Uri.EscapeDataString(paramValue);
        }

        return url;
    }

    /// <summary>
    /// Builds the URL of a live channel's stream.
    /// </summary>
    /// <param name="streamId">The Xtream stream id.</param>
    /// <param name="extension">The container, "ts" or "m3u8".</param>
    /// <returns>The stream URL.</returns>
    public string LiveStreamUrl(string streamId, string extension)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}/live/{1}/{2}/{3}.{4}",
            BaseUrl,
            Uri.EscapeDataString(Username),
            Uri.EscapeDataString(Password),
            Uri.EscapeDataString(streamId),
            extension);
    }

    /// <summary>
    /// Builds the URL of a film.
    /// </summary>
    /// <param name="streamId">The Xtream stream id.</param>
    /// <param name="extension">The file extension, e.g. "mkv".</param>
    /// <returns>The film URL.</returns>
    public string VodStreamUrl(string streamId, string extension)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}/movie/{1}/{2}/{3}.{4}",
            BaseUrl,
            Uri.EscapeDataString(Username),
            Uri.EscapeDataString(Password),
            Uri.EscapeDataString(streamId),
            Uri.EscapeDataString(extension));
    }

    /// <summary>
    /// Builds the URL of a series episode.
    /// </summary>
    /// <param name="episodeId">The Xtream episode id.</param>
    /// <param name="extension">The file extension, e.g. "mkv".</param>
    /// <returns>The episode URL.</returns>
    public string SeriesStreamUrl(string episodeId, string extension)
    {
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0}/series/{1}/{2}/{3}.{4}",
            BaseUrl,
            Uri.EscapeDataString(Username),
            Uri.EscapeDataString(Password),
            Uri.EscapeDataString(episodeId),
            Uri.EscapeDataString(extension));
    }

    /// <summary>
    /// Gets a short key that changes when the provider or account changes.
    /// </summary>
    /// <returns>The key.</returns>
    public string CacheKey()
    {
        return BaseUrl + "|" + Username;
    }
}
