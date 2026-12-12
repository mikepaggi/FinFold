using System;
using System.Threading;
using System.Threading.Tasks;
using FinFold.History;
using FinFold.Merging;
using MediaBrowser.Controller.Library;

namespace FinFold.Triggers;

/// <summary>Runs a merge pass at the end of every library scan. Jellyfin finds this class by itself.</summary>
public class MergeAfterScanTask : ILibraryPostScanTask
{
    private readonly MergeService _mergeService;

    public MergeAfterScanTask(MergeService mergeService)
    {
        _mergeService = mergeService;
    }

    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.MergeAfterLibraryScan == false)
        {
            progress.Report(100);
            return;
        }

        await _mergeService.RunAsync(progress, cancellationToken, MergeTrigger.LibraryScan).ConfigureAwait(false);
    }
}
