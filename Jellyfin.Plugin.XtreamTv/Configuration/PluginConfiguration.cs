using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.XtreamTv.Configuration;

/// <summary>
/// Settings for the Xtream TV plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the provider's server address, e.g. http://example.com:8080.
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Xtream username.
    /// </summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Xtream password.
    /// </summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether adult categories and channels are hidden.
    /// </summary>
    public bool HideAdultContent { get; set; } = true;
}
