using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
using FinFold.Dates;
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
    private readonly DateKeeper _dates;

    public MergeService(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<MergeService> logger, HistoryStore history, DateKeeper dates)
        : this(libraryManager, fileSystem, logger, () => Plugin.Instance?.Configuration ?? new PluginConfiguration(), history, dates)
    {
    }

    /// <summary>Initializes a new instance with a custom settings source (used by tests).</summary>
    internal MergeService(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<MergeService> logger, Func<PluginConfiguration> getConfig, HistoryStore? history = null, DateKeeper? dates = null)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
        _getConfig = getConfig;
        _history = history;
        _dates = dates ?? new DateKeeper((string?)null);
        _merger = new VersionMerger(libraryManager);
    }

    /// <summary>Gets a value indicating whether a pass is running right now.</summary>
    public bool IsRunning => _gate.CurrentCount == 0;

    /// <summary>Says whether a file was overwritten with a new one, which made Jellyfin reset its date added.</summary>
    /// <param name="video">The movie or episode.</param>
    /// <returns>True when the next pass will put the date back.</returns>
    public bool HasLostItsDate(Video video) => _dates.WasOverwritten(video.Id, video.DateCreated, video.DateModified);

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
        var (candidates, videos, _, result) = Plan(config);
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

    private static MatchOptions Options(PluginConfiguration config) => new()
    {
        MatchOnTitleWhenNoProviderIds = config.MatchOnTitleWhenNoProviderIds,
        OnlyWithinSameLibrary = config.OnlyMergeWithinSameLibrary,
    };

    // Videos are the items FinFold may touch; Loaded is everything the library returned.
    private (List<MediaCandidate> Candidates, Dictionary<Guid, Video> Videos, Dictionary<Guid, Video> Loaded, DuplicateSearchResult Result) Plan(PluginConfiguration config)
    {
        var loaded = new Dictionary<Guid, Video>();
        var videos = new Dictionary<Guid, Video>();
        var candidates = new List<MediaCandidate>();
        if (config.MergeMovies)
        {
            AddCandidates(BaseItemKind.Movie, config, videos, loaded, candidates);
        }

        if (config.MergeEpisodes)
        {
            AddCandidates(BaseItemKind.Episode, config, videos, loaded, candidates);
        }

        return (candidates, videos, loaded, DuplicateFinder.Find(candidates, Options(config)));
    }

    private async Task<MergeReport> RunCoreAsync(IProgress<double>? progress, MergeTrigger trigger, CancellationToken cancellationToken)
    {
        var config = _getConfig();
        var (candidates, videos, loaded, result) = Plan(config);
        if (config.KeepOriginalDateAdded)
        {
            // Also in a dry run: this only takes notes, so the dates are there once Dry run is turned off.
            _dates.Observe(Known(candidates, videos), id => _libraryManager.RetrieveItem(id) is not null, config.PlaylistOrphanRetentionDays);
        }
        else
        {
            _dates.Reset();
        }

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

        if (config.KeepOriginalDateAdded && !config.DryRun)
        {
            await KeepDatesAsync(config, candidates, videos, loaded, cancellationToken).ConfigureAwait(false);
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

    private async Task KeepDatesAsync(
        PluginConfiguration config,
        List<MediaCandidate> candidates,
        Dictionary<Guid, Video> videos,
        Dictionary<Guid, Video> loaded,
        CancellationToken cancellationToken)
    {
        // 1. Files that were replaced: the new one takes over the date of the old one.
        var replaced = new List<Video>();
        var done = new List<RememberedDate>();
        foreach (var (date, ids) in _dates.FindReplacements(candidates, Options(config)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                foreach (var video in ids.Select(id => videos[id]).Where(v => v.DateCreated > date.DateAdded))
                {
                    await _merger.SetDateAddedAsync(video, date.DateAdded, cancellationToken).ConfigureAwait(false);
                    replaced.Add(video);
                    _logger.LogInformation("FinFold kept the date added of {Name} ({Date:u}) for its new file {Path}", video.Name, date.DateAdded, video.Path);
                }

                done.Add(date);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "FinFold could not keep the original date added of {Name}", date.Item.Name);
            }
        }

        // 2. Items with several versions. Also covers groups merged earlier (by FinFold before this setting, or by
        // hand in Jellyfin) and versions Jellyfin grouped because they share a folder.
        var versions = new List<Video>();
        foreach (var video in videos.Values.Where(v => !v.PrimaryVersionId.HasValue && (v.LinkedAlternateVersions.Length > 0 || v.LocalAlternateVersions.Length > 0)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                versions.AddRange(await _merger.KeepEarliestDateAddedAsync(video, cancellationToken, loaded).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "FinFold could not keep the original date added of {Path}", video.Path);
            }
        }

        if (versions.Count > 0)
        {
            _logger.LogInformation("FinFold moved the date added of {Count} merged versions back to when the movie or episode was first added", versions.Count);
        }

        // 3. The shows of the episodes above.
        var episodesBySeries = loaded.Values.OfType<Episode>().ToLookup(e => e.SeriesId);
        foreach (var seriesId in replaced.Concat(versions).OfType<Episode>().Select(e => e.SeriesId).Distinct().Where(id => !id.Equals(Guid.Empty)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await FixSeriesDatesAsync(seriesId, episodesBySeries[seriesId], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "FinFold could not update the dates of series {Id}", seriesId);
            }
        }

        _dates.Finish(Known(candidates, videos), done);
    }

    /// <summary>
    /// Moves a show's own dates back after its episodes' dates changed. Jellyfin works out "last episode added" while
    /// it scans, before FinFold runs, so without this the show stays on top of lists sorted by it until the next scan.
    /// </summary>
    private async Task FixSeriesDatesAsync(Guid seriesId, IEnumerable<Episode> episodes, CancellationToken cancellationToken)
    {
        var dates = episodes.Select(e => e.DateCreated).Where(d => d > DateTime.MinValue).ToList();
        if (dates.Count == 0 || _libraryManager.RetrieveItem(seriesId) is not Series series)
        {
            return;
        }

        var changed = false;
        if (series.DateLastMediaAdded > dates.Max())
        {
            series.DateLastMediaAdded = dates.Max();
            changed = true;
        }

        // The whole show folder was replaced: the show itself is a new item too.
        if (!_dates.KnowsSeries(seriesId) && series.DateCreated > dates.Min())
        {
            series.DateCreated = dates.Min();
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        await series.UpdateToRepositoryAsync(ItemUpdateType.MetadataImport, cancellationToken).ConfigureAwait(false);
        if (_libraryManager.GetItemById(seriesId) is Series cached && !ReferenceEquals(cached, series))
        {
            cached.DateLastMediaAdded = series.DateLastMediaAdded;
            cached.DateCreated = series.DateCreated;
        }
    }

    private static List<KnownItem> Known(List<MediaCandidate> candidates, Dictionary<Guid, Video> videos)
        => candidates.Select(c => new KnownItem { Item = c, DateAdded = videos[c.Id].DateCreated, FileModified = videos[c.Id].DateModified }).ToList();

    private void AddCandidates(BaseItemKind kind, PluginConfiguration config, Dictionary<Guid, Video> videos, Dictionary<Guid, Video> loaded, List<MediaCandidate> candidates)
    {
        var items = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = new[] { kind },
            IsVirtualItem = false,
            Recursive = true,
        });

        foreach (var item in items.OfType<Video>())
        {
            loaded[item.Id] = item;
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
            keys.Add(MediaCandidate.SeriesItemKey(episode.SeriesId));
        }

        return keys;
    }

    private static ItemRef Ref(Video item) => new() { Id = item.Id, Name = item.Name, Path = item.Path };

    private static string Describe(DuplicateGroup group, Dictionary<Guid, Video> videos)
        => string.Join(" | ", group.Items.Select(c => videos.TryGetValue(c.Id, out var v) ? v.Path : c.Id.ToString()));
}
