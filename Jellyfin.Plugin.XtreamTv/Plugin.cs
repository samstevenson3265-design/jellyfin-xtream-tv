using System;
using System.Collections.Generic;
using System.Globalization;
using Jellyfin.Plugin.XtreamTv.Configuration;
using Jellyfin.Plugin.XtreamTv.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.XtreamTv;

/// <summary>
/// Xtream TV: fast, IPTV-app-style browsing of an Xtream Codes provider.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// The plugin's unique id. Must match meta.json and configPage.html.
    /// </summary>
    public const string PluginId = "26062f56-bb61-4652-9205-cf24eb04dc1b";

    private readonly ITaskManager _taskManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="Plugin"/> class.
    /// </summary>
    /// <param name="applicationPaths">Jellyfin's application paths.</param>
    /// <param name="xmlSerializer">Jellyfin's XML serializer.</param>
    /// <param name="taskManager">Jellyfin's scheduled task manager.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer, ITaskManager taskManager)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        _taskManager = taskManager;
    }

    /// <inheritdoc />
    public override string Name => "Xtream TV";

    /// <inheritdoc />
    public override Guid Id => Guid.Parse(PluginId);

    /// <inheritdoc />
    public override string Description => "Fast, IPTV-app-style Live TV, films and series from an Xtream Codes provider.";

    /// <summary>
    /// Gets the running plugin instance.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        base.UpdateConfiguration(configuration);

        // New category choices: get the newly ticked ones ready in the background.
        try
        {
            _taskManager.QueueIfNotRunning<PrepareFoldersTask>();
        }
        catch (InvalidOperationException)
        {
            // The task isn't registered yet (server still starting); its startup run will cover it.
        }
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}.Configuration.configPage.html",
                    GetType().Namespace)
            }
        ];
    }
}
