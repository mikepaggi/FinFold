using System;
using System.Threading;
using System.Threading.Tasks;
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
/// post-scan tasks) and runs a merge pass once adds have been quiet for a while.
/// </summary>
public sealed class ItemAddedWatcher : IHostedService, IDisposable
{
    private readonly ILibraryManager _libraryManager;
    private readonly MergeService _mergeService;
    private readonly ILogger<ItemAddedWatcher> _logger;
    private readonly Timer _timer;
    private readonly CancellationTokenSource _stopping = new();

    public ItemAddedWatcher(ILibraryManager libraryManager, MergeService mergeService, ILogger<ItemAddedWatcher> logger)
    {
        _libraryManager = libraryManager;
        _mergeService = mergeService;
        _logger = logger;
        _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _libraryManager.ItemAdded -= OnItemAdded;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _stopping.Cancel();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _timer.Dispose();
        _stopping.Dispose();
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        var config = Plugin.Instance?.Configuration;
        if (config is null || !config.MergeWhenItemsAdded)
        {
            return;
        }

        if (e.Item is not (Movie or Episode) || e.Item is Video { PrimaryVersionId: not null })
        {
            return;
        }

        // Restart the countdown on every add, so a big import is handled once at the end.
        var delay = TimeSpan.FromSeconds(Math.Max(5, config.ItemAddedDelaySeconds));
        _timer.Change(delay, Timeout.InfiniteTimeSpan);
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
