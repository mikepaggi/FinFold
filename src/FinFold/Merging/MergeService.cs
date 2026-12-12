using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FinFold.Configuration;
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

    public MergeService(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<MergeService> logger)
        : this(libraryManager, fileSystem, logger, () => Plugin.Instance?.Configuration ?? new PluginConfiguration())
    {
    }

    /// <summary>Initializes a new instance with a custom settings source (used by tests).</summary>
    internal MergeService(ILibraryManager libraryManager, IFileSystem fileSystem, ILogger<MergeService> logger, Func<PluginConfiguration> getConfig)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
        _getConfig = getConfig;
        _merger = new VersionMerger(libraryManager);
    }

    /// <summary>Gets a value indicating whether a pass is running right now.</summary>
    public bool IsRunning => _gate.CurrentCount == 0;

    public async Task<MergeReport> RunAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await RunCoreAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<MergeReport> RunCoreAsync(IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var config = _getConfig();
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

        progress?.Report(10);
        var result = DuplicateFinder.Find(candidates, options);

        foreach (var conflict in result.Conflicts)
        {
            _logger.LogWarning(
                "FinFold skipped {Count} items that look alike but carry different provider ids: {Items}",
                conflict.Items.Count,
                Describe(conflict, videos));
        }

        int merged = 0, folded = 0, failed = 0, done = 0;
        foreach (var group in result.Groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var items = group.Items.Select(c => videos[c.Id]).ToList();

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
                    _logger.LogError(ex, "FinFold could not merge {Items}", Describe(group, videos));
                }
            }

            progress?.Report(10 + (90.0 * ++done / Math.Max(1, result.Groups.Count)));
        }

        progress?.Report(100);
        var report = new MergeReport(candidates.Count, merged, folded, result.Conflicts.Count, failed);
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

    private static string Describe(DuplicateGroup group, Dictionary<Guid, Video> videos)
        => string.Join(" | ", group.Items.Select(c => videos.TryGetValue(c.Id, out var v) ? v.Path : c.Id.ToString()));
}
