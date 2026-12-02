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

    /// <summary>
    /// Gets or sets the ids of live TV categories the user has switched off.
    /// </summary>
#pragma warning disable CA1819 // Arrays keep the XML settings file simple.
    public string[] HiddenLiveCategories { get; set; } = [];

    /// <summary>
    /// Gets or sets the ids of film categories the user has switched off.
    /// </summary>
    public string[] HiddenVodCategories { get; set; } = [];

    /// <summary>
    /// Gets or sets the ids of series categories the user has switched off.
    /// </summary>
    public string[] HiddenSeriesCategories { get; set; } = [];
#pragma warning restore CA1819

    /// <summary>
    /// Gets or sets a value indicating whether ticked categories are prepared in the background,
    /// so they open instantly.
    /// </summary>
    public bool PrepareInBackground { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether live channels are sent straight to the TV (fastest start)
    /// rather than repackaged by Jellyfin (keeps sound in sync on TVs that drift).
    /// </summary>
    public bool LiveDirectPlay { get; set; }
}
