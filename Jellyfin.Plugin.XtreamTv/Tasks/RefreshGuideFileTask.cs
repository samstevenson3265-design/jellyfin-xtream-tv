using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Guide;
using Jellyfin.Plugin.XtreamTv.LiveTv;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.XtreamTv.Tasks;

/// <summary>
/// Fetches the provider's programme data for the guide in the background, so Jellyfin's guide
/// refresh gets it instantly.
/// </summary>
public class RefreshGuideFileTask : IScheduledTask
{
    private readonly GuideFileBuilder _guideFileBuilder;
    private readonly IConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshGuideFileTask"/> class.
    /// </summary>
    /// <param name="guideFileBuilder">The guide file builder.</param>
    /// <param name="configurationManager">Jellyfin's configuration manager.</param>
    public RefreshGuideFileTask(GuideFileBuilder guideFileBuilder, IConfigurationManager configurationManager)
    {
        _guideFileBuilder = guideFileBuilder;
        _configurationManager = configurationManager;
    }

    /// <inheritdoc />
    public string Name => "Fetch Xtream TV guide";

    /// <inheritdoc />
    public string Key => "XtreamTvRefreshGuideFile";

    /// <inheritdoc />
    public string Description => "Fetches what's on for the Xtream TV guide channels from your provider.";

    /// <inheritdoc />
    public string Category => "Xtream TV";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger },
            new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(3).Ticks },
        ];
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Only needed once the Xtream TV tuner has been added in Jellyfin's Live TV settings.
        var liveTv = _configurationManager.GetConfiguration<LiveTvOptions>("livetv");
        if (liveTv.TunerHosts?.Any(t => string.Equals(t.Type, XtreamTunerHost.TunerType, StringComparison.OrdinalIgnoreCase)) == true)
        {
            await _guideFileBuilder.BuildAsync(force: true, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(100);
    }
}
