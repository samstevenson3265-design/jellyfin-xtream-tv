using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.XtreamTv.Channels;
using Jellyfin.Plugin.XtreamTv.Xtream;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.XtreamTv.Tasks;

/// <summary>
/// Opens the ticked categories in the background so they're ready before anyone browses them.
/// </summary>
/// <remarks>
/// IPTV apps download their lists up front so browsing is instant. Jellyfin instead builds a folder
/// the first time someone opens it, which takes a fraction of a second per item. This task does that
/// work ahead of time for the categories the user has kept ticked. It stops after a set number of new
/// items per run, so an unfiltered provider can't flood Jellyfin's database.
/// </remarks>
public class PrepareFoldersTask : IScheduledTask
{
    private const int MaxNewItemsPerRun = 6000;
    private const int MaxLiveCategories = 60;
    private const int MaxOtherCategories = 60;

    private readonly IChannelManager _channelManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PrepareFoldersTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PrepareFoldersTask"/> class.
    /// </summary>
    /// <param name="channelManager">Jellyfin's channel manager.</param>
    /// <param name="libraryManager">Jellyfin's library manager.</param>
    /// <param name="logger">Logger.</param>
    public PrepareFoldersTask(IChannelManager channelManager, ILibraryManager libraryManager, ILogger<PrepareFoldersTask> logger)
    {
        _channelManager = channelManager;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Prepare Xtream TV categories";

    /// <inheritdoc />
    public string Key => "XtreamTvPrepareFolders";

    /// <inheritdoc />
    public string Description => "Loads your ticked Xtream TV categories in the background so they open instantly.";

    /// <inheritdoc />
    public string Category => "Xtream TV";

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        return
        [
            new TaskTriggerInfo { Type = TaskTriggerInfoType.StartupTrigger },
            new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(6).Ticks },
        ];
    }

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.PrepareInBackground || XtreamConnection.FromConfiguration(config) is null)
        {
            progress.Report(100);
            return;
        }

        // Make sure Jellyfin has created the sections themselves.
        await _channelManager.GetChannelsInternalAsync(new ChannelQuery()).ConfigureAwait(false);

        var budget = new Budget(MaxNewItemsPerRun);

        await PrepareAsync(XtreamLiveChannel.ChannelName, MaxLiveCategories, openRecent: false, budget, new SubProgress(progress, 0, 40), cancellationToken).ConfigureAwait(false);
        await PrepareAsync(XtreamFilmsChannel.ChannelName, MaxOtherCategories, openRecent: true, budget, new SubProgress(progress, 40, 70), cancellationToken).ConfigureAwait(false);
        await PrepareAsync(XtreamSeriesChannel.ChannelName, MaxOtherCategories, openRecent: true, budget, new SubProgress(progress, 70, 100), cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Xtream TV: background preparation finished, {Count} folders opened", budget.FoldersOpened);
        progress.Report(100);
    }

    private async Task PrepareAsync(string channelName, int maxCategories, bool openRecent, Budget budget, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var channelId = _libraryManager.GetNewItemId("Channel " + channelName, typeof(Channel));
        if (_channelManager.GetChannel(channelId.ToString("N", System.Globalization.CultureInfo.InvariantCulture)) is null)
        {
            return;
        }

        var categories = (await OpenAsync(channelId, Guid.Empty, cancellationToken).ConfigureAwait(false))
            .OfType<Folder>()
            .ToList();

        if (categories.Count > maxCategories)
        {
            _logger.LogInformation(
                "Xtream TV: {Channel} has {Count} ticked categories; preparing the first {Max}. Untick categories you don't watch to prepare the rest.",
                channelName,
                categories.Count,
                maxCategories);
            categories = categories.Take(maxCategories).ToList();
        }

        for (var i = 0; i < categories.Count && !budget.Spent; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var children = await OpenAsync(channelId, categories[i].Id, cancellationToken, budget).ConfigureAwait(false);

            // Big categories are split into folders: get "Recently added" ready too.
            if (openRecent && !budget.Spent)
            {
                var recent = children.OfType<Folder>().FirstOrDefault(f => f.Name == FolderSplitter.RecentName);
                if (recent is not null)
                {
                    await OpenAsync(channelId, recent.Id, cancellationToken, budget).ConfigureAwait(false);
                }
            }

            progress.Report(100.0 * (i + 1) / categories.Count);
        }

        if (budget.Spent)
        {
            _logger.LogInformation("Xtream TV: stopped preparing after {Max} new items; the rest load when opened", MaxNewItemsPerRun);
        }
    }

    private async Task<IReadOnlyList<BaseItem>> OpenAsync(Guid channelId, Guid folderId, CancellationToken cancellationToken, Budget? budget = null)
    {
        var before = budget is null ? 0 : CountChildren(channelId, folderId);
        var query = new InternalItemsQuery
        {
            ChannelIds = [channelId],
            ParentId = folderId,
        };

        try
        {
            var result = await _channelManager.GetChannelItemsInternal(query, new Progress<double>(), cancellationToken).ConfigureAwait(false);
            if (budget is not null)
            {
                budget.FoldersOpened++;
                budget.Spend(Math.Max(0, result.Items.Count - before));
            }

            return result.Items;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Xtream TV: couldn't prepare a folder");
            return [];
        }
    }

    private int CountChildren(Guid channelId, Guid folderId)
    {
        if (folderId.Equals(Guid.Empty))
        {
            return 0;
        }

        return _libraryManager.GetItemIds(new InternalItemsQuery { ParentId = folderId }).Count;
    }

    private sealed class Budget(int limit)
    {
        private int _used;

        public int FoldersOpened { get; set; }

        public bool Spent => _used >= limit;

        public void Spend(int count) => _used += count;
    }

    private sealed class SubProgress(IProgress<double> parent, double from, double to) : IProgress<double>
    {
        public void Report(double value) => parent.Report(from + ((to - from) * value / 100.0));
    }
}
