using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FinFold.History;
using FinFold.Merging;
using MediaBrowser.Model.Tasks;

namespace FinFold.Triggers;

/// <summary>
/// "Merge duplicate media" under Dashboard, Scheduled Tasks, so a pass can be run by hand. No default schedule,
/// because the post-scan task and the item-added watcher already cover normal use.
/// </summary>
public class MergeDuplicatesScheduledTask : IScheduledTask
{
    private readonly MergeService _mergeService;

    public MergeDuplicatesScheduledTask(MergeService mergeService)
    {
        _mergeService = mergeService;
    }

    public string Name => "Merge duplicate media";

    public string Key => "FinFoldMergeDuplicates";

    public string Description => "Finds movies and episodes that are in the library more than once and merges them into one item with several versions.";

    public string Category => "FinFold";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
        => _mergeService.RunAsync(progress, cancellationToken, MergeTrigger.ScheduledTask);

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => Array.Empty<TaskTriggerInfo>();
}
