using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Tasks;

namespace FinFold.Playlists;

/// <summary>
/// Scheduled task (Dashboard, Scheduled Tasks, FinFold) that retries every playlist entry still
/// waiting for its replacement file.
/// </summary>
public sealed class RepairPlaylistsTask : IScheduledTask
{
    private readonly PlaylistGuard _guard;

    /// <summary>
    /// Initializes a new instance of the <see cref="RepairPlaylistsTask"/> class.
    /// </summary>
    /// <param name="guard">The guard.</param>
    public RepairPlaylistsTask(PlaylistGuard guard) => _guard = guard;

    /// <inheritdoc />
    public string Name => "Repair playlists";

    /// <inheritdoc />
    public string Key => "FinFoldRepairPlaylists";

    /// <inheritdoc />
    public string Description => "Puts back playlist entries whose file was replaced or upgraded, once the new file is in the library.";

    /// <inheritdoc />
    public string Category => "FinFold";

    /// <inheritdoc />
    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        progress.Report(0);
        await _guard.RepairAllAsync(cancellationToken).ConfigureAwait(false);
        progress.Report(100);
    }

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.IntervalTrigger,
            IntervalTicks = TimeSpan.FromHours(6).Ticks,
        };
    }
}
