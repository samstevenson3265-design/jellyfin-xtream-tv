using Jellyfin.Plugin.XtreamTv.Channels;
using Jellyfin.Plugin.XtreamTv.Guide;
using Jellyfin.Plugin.XtreamTv.LiveTv;
using Jellyfin.Plugin.XtreamTv.Playback;
using Jellyfin.Plugin.XtreamTv.Xtream;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.XtreamTv;

/// <summary>
/// Tells Jellyfin about the plugin's services and channels when the server starts.
/// </summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <inheritdoc />
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<XtreamClient>();
        serviceCollection.AddSingleton<StreamSourceBuilder>();
        serviceCollection.AddSingleton<LineupBuilder>();
        serviceCollection.AddSingleton<GuideFileBuilder>();
        serviceCollection.AddSingleton<ITunerHost, XtreamTunerHost>();
        serviceCollection.AddSingleton<IChannel, XtreamLiveChannel>();
        serviceCollection.AddSingleton<IChannel, XtreamFilmsChannel>();
        serviceCollection.AddSingleton<IChannel, XtreamSeriesChannel>();
    }
}
