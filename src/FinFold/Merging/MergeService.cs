using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
using FinFold.History;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace FinFold.Merging;

/// <summary>Summary of one merge pass.</summary>
public sealed record MergeReport(int Scanned, int GroupsMerged, int ItemsFolded, int Conflicts, int Failed);

/// <summary>One group the next pass would merge, or a look-alike group it would skip.</summary>
public sealed class PreviewGroup
{
    /// <summary>Gets or sets "Movie" or "Episode".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Gets or sets the item the others would become versions of (null for a conflict).</summary>
    public ItemRef? Primary { get; set; }

    /// <summary>Gets or sets the other items (every item, for a conflict).</summary>
    public List<ItemRef> Items { get; set; } = [];

    /// <summary>Gets or sets why a conflict was skipped (null for a group that would be merged).</summary>
    public string? Reason { get; set; }
}

/// <summary>What the next merge pass would do with the current settings.</summary>
public sealed class MergePreview
{
    /// <summary>Gets or sets when the preview was made.</summary>
    public DateTime CreatedUtc { get; set; }

    /// <summary>Gets or sets a value indicating whether Dry run is on right now.</summary>
    public bool DryRun { get; set; }

    /// <summary>Gets or sets how many items were checked.</summary>
    public int Scanned { get; set; }

    /// <summary>Gets or sets the groups that would be merged.</summary>
    public List<PreviewGroup> Groups { get; set; } = [];

    /// <summary>Gets or sets the look-alike groups that would be skipped because their provider ids differ.</summary>
    public List<PreviewGroup> Conflicts { get; set; } = [];
}

/// <summary>
/// Reads movies and episodes from the library, finds duplicates and merges them. Only one pass runs at a time.
/// </summary>
public class MergeService
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly VersionMerger _merger;
    private readonly ILogger<MergeService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<PluginConfiguration> _getConfig;
    private readonly HistoryStore? _history;

    public MergeService(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<MergeService> logger, HistoryStore history)
        : this(libraryManager, fileSystem, logger, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), history)
    {
    }

    /// <summary>Initializes a new instance with a custom settings source (used by tests).</summary>
    internal MergeService(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<MergeService> logger, Func<PluginConfiguration> getConfig, HistoryStore? history = null)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
        _getConfig = getConfig;
        _history = history;
        _merger = new VersionMerger(libraryManager);
    }

    /// <summary>Gets a value indicating whether a pass is running right now.</summary>
    public bool IsRunning => _gate.CurrentCount == 0;

    public async Task<MergeReport> RunAsync(IProgress<double>? progress, CancellationToken cancellationToken, MergeTrigger trigger = MergeTrigger.ScheduledTask)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunCoreAsync(progress, trigger, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Works out what the next pass would merge with the current settings, without changing anything
    /// and without writing to the history. Ignores Dry run.
    /// </summary>
    /// <returns>The preview.</returns>
    public MergePreview Preview()
    {
        var config = _getConfig();
        var (candidates, videos, result) = Plan(config);
        return new MergePreview
        {
            CreatedUtc = DateTime.UtcNow,
            DryRun = config.DryRun,
            Scanned = candidates.Count,
            Groups = result.Groups.Select(g =>
            {
                var items = g.Items.Select(c => videos[c.Id]).ToList();
                var primary = VersionMerger.ChoosePrimary(items);
                return new PreviewGroup
                {
                    Kind = g.Items[0].Kind.ToString(),
                    Primary = Ref(primary),
                    Items = items.Where(i => !i.Id.Equals(primary.Id)).Select(Ref).ToList(),
                };
            }).ToList(),
            Conflicts = result.Conflicts.Select(g => new PreviewGroup
            {
                Kind = g.Items[0].Kind.ToString(),
                Items = g.Items.Select(c => Ref(videos[c.Id])).ToList(),
                Reason = g.Reason,
            }).ToList(),
        };
    }

    private (List<MediaCandidate> Candidates, Dictionary<Guid, Video> Videos, DuplicateSearchResult Result) Plan(PluginConfiguration config)
    {
        var options = new MatchOptions
        {
            MatchOnTitleWhenNoProviderIds = config.MatchOnTitleWhenNoProviderIds,
            OnlyWithinSameLibrary = config.OnlyMergeWithinSameLibrary,
        };

        var videos = new Dictionary<Guid, Video>();
        var candidates = new List<MediaCandidate>();
        if (config.MergeMovies)
        {
            AddCandidates(BaseItemKind.Movie, config, videos, candidates);
        }

        if (config.MergeEpisodes)
        {
            AddCandidates(BaseItemKind.Episode, config, videos, candidates);
        }

        return (candidates, videos, DuplicateFinder.Find(candidates, options));
    }

    private async Task<MergeReport> RunCoreAsync(IProgress<double>? progress, MergeTrigger trigger, CancellationToken cancellationToken)
    {
        var config = _getConfig();
        var (candidates, videos, result) = Plan(config);
        progress?.Report(10);
        var records = new List<MergeRecord>();

        foreach (var conflict in result.Conflicts)
        {
            _logger.LogWarning(
                "FinFold skipped {Count} items that look alike ({Reason}): {Items}",
                conflict.Items.Count,
                conflict.Reason ?? "they disagree",
                Describe(conflict, videos));
        }

        int merged = 0, folded = 0, failed = 0, done = 0;
        foreach (var group in result.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var items = group.Items.Select(c => videos[c.Id]).ToList();

            // Capture names and paths before merging: the merge changes the items.
            var chosen = VersionMerger.ChoosePrimary(items);
            var record = new MergeRecord
            {
                TimeUtc = DateTime.UtcNow,
                Trigger = trigger,
                DryRun = config.DryRun,
                Kind = group.Items[0].Kind.ToString(),
                Primary = Ref(chosen),
                Merged = items.Where(i => !i.Id.Equals(chosen.Id)).Select(Ref).ToList(),
            };

            if (config.DryRun)
            {
                _logger.LogInformation("FinFold dry run, would merge: {Items}", Describe(group, videos));
            }
            else
            {
                try
                {
                    var primary = await _merger.MergeAsync(items, cancellationToken).ConfigureAwait(false);
                    merged++;
                    folded += items.Count - 1;
                    _logger.LogInformation("FinFold merged {Count} copies of {Name} into {Path}", items.Count, primary.Name, primary.Path);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    record.Failed = true;
                    record.Error = ex.Message;
                    _logger.LogError(ex, "FinFold could not merge {Items}", Describe(group, videos));
                }
            }

            records.Add(record);

            progress?.Report(10 + (90.0 * ++done / Math.Max(1, result.Groups.Count)));
        }

        var datesKept = 0;
        if (config.KeepOriginalDateAdded && !config.DryRun)
        {
            // Also covers groups merged earlier (by FinFold before this setting, or by hand in Jellyfin).
            foreach (var video in videos.Values.Where(v => !v.PrimaryVersionId.HasValue && v.LinkedAlternateVersions.Length > 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    datesKept += await _merger.KeepEarliestDateAddedAsync(video, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "FinFold could not keep the original date added of {Path}", video.Path);
                }
            }

            if (datesKept > 0)
            {
                _logger.LogInformation("FinFold moved the date added of {Count} merged versions back to when the movie or episode was first added", datesKept);
            }
        }

        progress?.Report(100);
        var report = new MergeReport(candidates.Count, merged, folded, result.Conflicts.Count, failed);
        _history?.RecordRun(
            new MergeRunRecord
            {
                FinishedUtc = DateTime.UtcNow,
                Trigger = trigger,
                DryRun = config.DryRun,
                Scanned = report.Scanned,
                // In a dry run, count what would have been merged.
                GroupsMerged = config.DryRun ? records.Count : report.GroupsMerged,
                ItemsFolded = config.DryRun ? records.Sum(r => r.Merged.Count) : report.ItemsFolded,
                Conflicts = report.Conflicts,
                Failed = report.Failed,
            },
            records);
        _logger.LogInformation(
            "FinFold pass done: {Scanned} items checked, {Merged} groups merged, {Folded} copies folded, {Conflicts} conflicts skipped, {Failed} failed",
            report.Scanned,
            report.GroupsMerged,
            report.ItemsFolded,
            report.Conflicts,
            report.Failed);
        return report;
    }

    private void AddCandidates(BaseItemKind kind, PluginConfiguration config, Dictionary<Guid, Video> videos, List<MediaCandidate> candidates)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { kind },
            IsVirtualItem = false,
            Recursive = true,
        });

        foreach (var item in items.OfType<Video>())
        {
            if (!IsEligible(item, config))
            {
                continue;
            }

            videos[item.Id] = item;
            candidates.Add(ToCandidate(item, config));
        }
    }

    private bool IsEligible(Video item, PluginConfiguration config)
    {
        // Already a version of something else, an extra/trailer, or not a real file: leave it alone.
        if (item.PrimaryVersionId.HasValue || item.ExtraType.HasValue || !item.OwnerId.Equals(Guid.Empty))
        {
            return false;
        }

        if (string.IsNullOrEmpty(item.Path) || item.IsVirtualItem)
        {
            return false;
        }

        return !config.ExcludedPaths.Any(p => !string.IsNullOrWhiteSpace(p) && _fileSystem.ContainsSubPath(p, item.Path));
    }

    private MediaCandidate ToCandidate(Video item, PluginConfiguration config)
    {
        Guid? libraryId = null;
        if (config.OnlyMergeWithinSameLibrary)
        {
            libraryId = _libraryManager.GetCollectionFolders(item).FirstOrDefault()?.Id;
        }

        if (item is Episode episode)
        {
            return new MediaCandidate
            {
                Id = item.Id,
                Kind = CandidateKind.Episode,
                Name = item.Name,
                Year = item.ProductionYear,
                Path = item.Path,
                ProviderIds = new Dictionary<string, string>(item.ProviderIds, StringComparer.OrdinalIgnoreCase),
                LibraryId = libraryId,
                SeriesKeys = GetSeriesKeys(episode),
                SeasonNumber = episode.ParentIndexNumber,
                EpisodeNumber = episode.IndexNumber,
                EpisodeNumberEnd = episode.IndexNumberEnd,
            };
        }

        return new MediaCandidate
        {
            Id = item.Id,
            Kind = CandidateKind.Movie,
            Name = item.Name,
            Year = item.ProductionYear,
            Path = item.Path,
            ProviderIds = new Dictionary<string, string>(item.ProviderIds, StringComparer.OrdinalIgnoreCase),
            LibraryId = libraryId,
        };
    }

    private static List<string> GetSeriesKeys(Episode episode)
    {
        var keys = new List<string>();
        var series = episode.Series;
        if (series is not null)
        {
            foreach (var provider in DuplicateFinder.IdentityProviders)
            {
                if (series.ProviderIds.TryGetValue(provider, out var id) && !string.IsNullOrWhiteSpace(id))
                {
                    keys.Add(provider.ToLowerInvariant() + ":" + id.Trim());
                }
            }
        }

        if (!episode.SeriesId.Equals(Guid.Empty))
        {
            keys.Add("series:" + episode.SeriesId.ToString("N"));
        }

        return keys;
    }

    private static ItemRef Ref(Video item) => new() { Id = item.Id, Name = item.Name, Path = item.Path };

    private static string Describe(DuplicateGroup group, Dictionary<Guid, Video> videos)
        => string.Join(" | ", group.Items.Select(c => videos.TryGetValue(c.Id, out var v) ? v.Path : c.Id.ToString()));
}
