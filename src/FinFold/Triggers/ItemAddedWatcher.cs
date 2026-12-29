using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
using FinFold.History;
using FinFold.Merging;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FinFold.Triggers;

/// <summary>
/// Watches for new movies and episodes (for example from real-time monitoring, which does not run
/// post-scan tasks) and runs a merge pass once adds have been quiet for a while. A new item often
/// gets its TMDB/IMDb ids only when its metadata is fetched, after it was added, so the countdown
/// also restarts when a new item's metadata arrives; otherwise it would stay unmerged (and listed as
/// new) until the next library scan.
/// </summary>
public sealed class ItemAddedWatcher : IHostedService, IDisposable
{
    private readonly ILibraryManager _libraryManager;
    private readonly MergeService _mergeService;
    private readonly ILogger<ItemAddedWatcher> _logger;
    private readonly Timer _timer;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ConcurrentDictionary<Guid, byte> _waitingForMetadata = new();

    private readonly Func<PluginConfiguration?> _getConfig;

    public ItemAddedWatcher(ILibraryManager libraryManager, MergeService mergeService, ILogger<ItemAddedWatcher> logger)
        : this(libraryManager, mergeService, logger, () => Plugin.Instance?.Configuration)
    {
    }

    /// <summary>Initializes a new instance with a custom settings source (used by tests).</summary>
    internal ItemAddedWatcher(ILibraryManager libraryManager, MergeService mergeService, ILogger<ItemAddedWatcher> logger, Func<PluginConfiguration?> getConfig)
    {
        _getConfig = getConfig;
        _libraryManager = libraryManager;
        _mergeService = mergeService;
        _logger = logger;
        _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        _libraryManager.ItemUpdated += OnItemUpdated;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _libraryManager.ItemUpdated -= OnItemUpdated;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer.Dispose();
        _stopping.Dispose();
    }

    /// <summary>Gets how many new items are still waiting for their metadata (for tests).</summary>
    internal int WaitingForMetadata => _waitingForMetadata.Count;

    /// <summary>Gets how many times the countdown was (re)started (for tests).</summary>
    internal int CountdownStarts { get; private set; }

    internal void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var config = _getConfig();
        if (config is null || !config.MergeWhenItemsAdded || !IsUnmergedVideo(e.Item))
        {
            return;
        }

        _waitingForMetadata.TryAdd(e.Item.Id, 0);
        Restart(config.ItemAddedDelaySeconds);
    }

    internal void OnItemUpdated(object? sender, ItemChangeEventArgs e)
    {
        var config = _getConfig();
        if (config is null || !config.MergeWhenItemsAdded || e.Item is null)
        {
            return;
        }

        // Only when metadata came in (FinFold's own merges are MetadataEdit), and only for new items and
        // for files that were overwritten, which resets their date added.
        if ((e.UpdateReason & (ItemUpdateType.MetadataDownload | ItemUpdateType.MetadataImport)) == 0
            || !IsUnmergedVideo(e.Item)
            || (!_waitingForMetadata.TryRemove(e.Item.Id, out _)
                && !(config.KeepOriginalDateAdded && !config.DryRun && _mergeService.HasLostItsDate((Video)e.Item))))
        {
            return;
        }

        Restart(config.ItemAddedDelaySeconds);
    }

    private static bool IsUnmergedVideo(BaseItem? item)
        => item is Movie or Episode && item is not Video { PrimaryVersionId: not null };

    private void Restart(int delaySeconds)
    {
        // Restart the countdown on every add, so a big import is handled once at the end.
        if (_waitingForMetadata.Count > 10000)
        {
            _waitingForMetadata.Clear();
        }

        CountdownStarts++;
        _timer.Change(TimeSpan.FromSeconds(Math.Max(5, delaySeconds)), Timeout.InfiniteTimeSpan);
    }

    private async void OnTimer(object? state)
    {
        try
        {
            if (_libraryManager.IsScanRunning)
            {
                // The post-scan task will handle it; check again later in case that is turned off.
                _timer.Change(TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
                return;
            }

            await _mergeService.RunAsync(null, _stopping.Token, MergeTrigger.NewItems).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "FinFold merge after new items failed");
        }
    }
}
