using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FinFold.History;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Microsoft.Extensions.Logging;

namespace FinFold.Playlists;

/// <summary>
/// Keeps playlist entries alive when the file behind them is replaced, upgraded or re-added
/// under a new id. When an item that sat in a playlist disappears, the entry is remembered
/// ("orphaned") and put back, at the same position, as soon as matching content shows up.
/// </summary>
public sealed class PlaylistGuard : IDisposable
{
    private static readonly JsonSerializerOptions _json = new() { WriteIndented = true };

    private readonly ILibraryManager _libraryManager;
    private readonly IPlaylistManager _playlistManager;
    private readonly ICollectionManager _collectionManager;
    private readonly PlaylistSnapshot _snapshot;
    private readonly PlaylistGuardOptions _options;
    private readonly ILogger<PlaylistGuard> _logger;
    private readonly HistoryStore? _history;
    private readonly string _orphanFile;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<OrphanedEntry> _orphans = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistGuard"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="playlistManager">The playlist manager.</param>
    /// <param name="snapshot">The playlist snapshot.</param>
    /// <param name="options">The options.</param>
    /// <param name="appPaths">The application paths.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="history">Where repairs are recorded.</param>
    /// <param name="collectionManager">The collection manager.</param>
    public PlaylistGuard(
        ILibraryManager libraryManager,
        IPlaylistManager playlistManager,
        PlaylistSnapshot snapshot,
        PlaylistGuardOptions options,
        IApplicationPaths appPaths,
        ILogger<PlaylistGuard> logger,
        HistoryStore history,
        ICollectionManager collectionManager)
    {
        _collectionManager = collectionManager;
        _history = history;
        _libraryManager = libraryManager;
        _playlistManager = playlistManager;
        _snapshot = snapshot;
        _options = options;
        _logger = logger;
        _orphanFile = Path.Combine(appPaths.DataPath, "finfold", "playlist-orphans.json");
    }

    /// <summary>Gets the number of entries waiting for a replacement.</summary>
    public int PendingCount => _orphans.Count;

    /// <summary>Gets a copy of the entries waiting for a replacement.</summary>
    /// <returns>The pending entries.</returns>
    public async Task<IReadOnlyList<OrphanedEntry>> GetPendingAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return _orphans.ToList();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Loads saved orphans and takes the first snapshot.</summary>
    public void Start()
    {
        LoadOrphans();
        var count = _snapshot.RebuildAll();
        _logger.LogInformation("FinFold playlist guard watching {Count} playlists, {Pending} entries waiting for a replacement", count, _orphans.Count);
    }

    /// <summary>Called when any library item is removed.</summary>
    /// <param name="item">The removed item.</param>
    /// <returns>A task.</returns>
    public async Task OnItemRemovedAsync(BaseItem item)
    {
        if (item is Playlist or BoxSet)
        {
            _snapshot.Forget(item.Id);
            return;
        }

        if (!(_options.Enabled || _options.CollectionsEnabled) || item.IsFolder)
        {
            return;
        }

        var entries = _snapshot.FindEntries(item.Id);
        if (entries.Count == 0)
        {
            return;
        }

        var fingerprint = ItemFingerprint.From(item);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var (playlistId, position) in entries)
            {
                var container = _libraryManager.GetItemById(playlistId) is BoxSet ? RepairContainer.Collection : RepairContainer.Playlist;
                if (!IsEnabled(container))
                {
                    continue;
                }

                _logger.LogInformation("FinFold: '{Name}' was removed but sits in {Container} {Playlist} at #{Position}; will restore it when a replacement appears", item.Name, container, playlistId, position + 1);
                _orphans.Add(new OrphanedEntry
                {
                    PlaylistId = playlistId,
                    Container = container,
                    Position = position,
                    OldItemId = item.Id,
                    Fingerprint = fingerprint,
                    RemovedUtc = DateTime.UtcNow,
                });
            }

            // The replacement may already be in the library (scan added it before removing the old one).
            await ResolveAsync(_orphans.Where(o => o.OldItemId.Equals(item.Id)).ToList()).ConfigureAwait(false);
            SaveOrphans();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called when any library item is added or updated.</summary>
    /// <param name="item">The item.</param>
    /// <returns>A task.</returns>
    public async Task OnItemChangedAsync(BaseItem item)
    {
        if (item is Playlist or BoxSet)
        {
            _snapshot.Refresh(item.Id);
            return;
        }

        if (!(_options.Enabled || _options.CollectionsEnabled) || item.IsFolder || _orphans.Count == 0)
        {
            return;
        }

        // Cheap in-memory check first; metadata (provider ids) often arrives with a later update.
        var fp = ItemFingerprint.From(item);
        List<OrphanedEntry> candidates;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            candidates = _orphans
                .Where(o => IsEnabled(o.Container) && o.Fingerprint.Compare(fp, _options.AllowNameOnlyMatch) != MatchStrength.None)
                .ToList();
            if (candidates.Count > 0)
            {
                await ResolveAsync(candidates).ConfigureAwait(false);
                SaveOrphans();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Full pass: re-reads playlists, expires old orphans and retries all of them.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The number of entries restored.</returns>
    public async Task<int> RepairAllAsync(CancellationToken cancellationToken)
    {
        _snapshot.RebuildAll();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-_options.OrphanRetentionDays);
            var expiredEntries = _orphans.Where(o => o.RemovedUtc < cutoff).ToList();
            foreach (var orphan in expiredEntries)
            {
                _orphans.Remove(orphan);
                _history?.RecordPlaylistRepair(new PlaylistRepairRecord
                {
                    TimeUtc = DateTime.UtcNow,
                    Outcome = PlaylistRepairOutcome.GaveUp,
                    PlaylistId = orphan.PlaylistId,
                    Container = orphan.Container,
                    PlaylistName = _libraryManager.GetItemById(orphan.PlaylistId)?.Name,
                    Position = orphan.Position + 1,
                    ItemName = orphan.Fingerprint.Name,
                    OldItemId = orphan.OldItemId,
                    RemovedUtc = orphan.RemovedUtc,
                });
            }

            var expired = expiredEntries.Count;
            if (expired > 0)
            {
                _logger.LogInformation("FinFold: gave up on {Count} playlist entries older than {Days} days", expired, _options.OrphanRetentionDays);
            }

            var before = _orphans.Count;
            await ResolveAsync(_orphans.Where(o => IsEnabled(o.Container)).ToList()).ConfigureAwait(false);
            SaveOrphans();
            return before - _orphans.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    // Caller holds _gate. Restores in playlist order so earlier positions are filled first.
    private async Task ResolveAsync(List<OrphanedEntry> batch)
    {
        foreach (var orphan in batch.OrderBy(o => o.PlaylistId).ThenBy(o => o.Position))
        {
            try
            {
                var container = _libraryManager.GetItemById(orphan.PlaylistId);
                if (container is not (Playlist or BoxSet))
                {
                    _orphans.Remove(orphan); // playlist or collection deleted
                    continue;
                }

                var replacement = FindReplacement(orphan);
                if (replacement is null)
                {
                    continue;
                }

                if (container is BoxSet collection)
                {
                    await RestoreToCollectionAsync(collection, orphan, replacement).ConfigureAwait(false);
                }
                else
                {
                    await RestoreAsync((Playlist)container, orphan, replacement).ConfigureAwait(false);
                }

                _orphans.Remove(orphan);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "FinFold: could not restore '{Name}' in playlist {Playlist}", orphan.Fingerprint.Name, orphan.PlaylistId);
            }
        }
    }

    private BaseItem? FindReplacement(OrphanedEntry orphan)
    {
        var fp = orphan.Fingerprint;
        var found = new Dictionary<Guid, (BaseItem Item, MatchStrength Strength)>();

        void Consider(IEnumerable<BaseItem> items)
        {
            foreach (var item in items)
            {
                if (item.Id.Equals(orphan.OldItemId) || item.IsVirtualItem)
                {
                    continue;
                }

                var strength = fp.Compare(ItemFingerprint.From(item), _options.AllowNameOnlyMatch);
                if (strength != MatchStrength.None)
                {
                    // Point at the primary version, never at an alternate that was merged into it.
                    var target = item is Video { PrimaryVersionId: { } primaryId }
                        ? _libraryManager.GetItemById(primaryId) ?? item
                        : item;
                    found[target.Id] = (target, strength);
                }
            }
        }

        foreach (var key in fp.ProviderKeys)
        {
            var split = key.IndexOf('=', StringComparison.Ordinal);
            Consider(_libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [fp.Kind],
                Recursive = true,
                HasAnyProviderId = new Dictionary<string, string> { [key[..split]] = key[(split + 1)..] },
            }));
        }

        if (found.Count == 0 && _options.AllowNameOnlyMatch)
        {
            // GUESS: narrowing queries for the name fallback. Episode titles change often, so episodes
            // are looked up by season/episode number and the series name is checked by the fingerprint.
            var query = new InternalItemsQuery { IncludeItemTypes = [fp.Kind], Recursive = true, Limit = 200 };
            if (fp.Kind == BaseItemKind.Episode && TryParseEpisode(fp.NameKey, out var season, out var episode))
            {
                query.ParentIndexNumber = season;
                query.IndexNumber = episode;
            }
            else
            {
                query.Name = fp.Name;
            }

            Consider(_libraryManager.GetItemList(query));
        }

        if (found.Count == 0)
        {
            return null;
        }

        var strong = found.Values.Where(f => f.Strength == MatchStrength.Provider).ToList();
        if (strong.Count > 0)
        {
            // Several copies of the same movie: take the newest file, it is most likely the upgrade.
            return strong.OrderByDescending(f => f.Item.DateCreated).First().Item;
        }

        if (found.Count == 1)
        {
            return found.Values.First().Item;
        }

        _logger.LogInformation("FinFold: '{Name}' has {Count} possible replacements by name only; leaving playlist {Playlist} alone", fp.Name, found.Count, orphan.PlaylistId);
        return null;
    }

    private async Task RestoreAsync(Playlist playlist, OrphanedEntry orphan, BaseItem replacement)
    {
        var live = _snapshot.ReadLive(playlist.Id);
        if (live.Contains(replacement.Id))
        {
            // Already there: Jellyfin rerouted it itself (version merge) or the user re-added it.
            _logger.LogDebug("FinFold: '{Name}' is already in playlist {Playlist}", replacement.Name, playlist.Name);
            return;
        }

        // Jellyfin has already dropped the old row from the database but a cached playlist object
        // may still hold it. Sync the in-memory list to the database before inserting.
        playlist.LinkedChildren = live
            .Select(id => new LinkedChild { ItemId = id, Type = LinkedChildType.Manual })
            .ToArray();

        var position = Math.Min(orphan.Position, live.Length);
        await _playlistManager.AddItemToPlaylistAsync(playlist.Id, [replacement.Id], position, Guid.Empty).ConfigureAwait(false);
        _snapshot.Refresh(playlist.Id);

        _history?.RecordPlaylistRepair(new PlaylistRepairRecord
        {
            TimeUtc = DateTime.UtcNow,
            Outcome = PlaylistRepairOutcome.Restored,
            PlaylistId = playlist.Id,
            Container = RepairContainer.Playlist,
            PlaylistName = playlist.Name,
            Position = position + 1,
            ItemName = replacement.Name,
            OldItemId = orphan.OldItemId,
            NewItemId = replacement.Id,
            NewItemPath = replacement.Path,
            RemovedUtc = orphan.RemovedUtc,
        });

        _logger.LogInformation("FinFold: restored '{Name}' in playlist '{Playlist}' at #{Position} (was {Old}, now {New})", replacement.Name, playlist.Name, position + 1, orphan.OldItemId, replacement.Id);
    }

    private bool IsEnabled(RepairContainer container)
        => container == RepairContainer.Collection ? _options.CollectionsEnabled : _options.Enabled;

    private async Task RestoreToCollectionAsync(BoxSet collection, OrphanedEntry orphan, BaseItem replacement)
    {
        var live = _snapshot.ReadLive(collection.Id);
        if (live.Contains(replacement.Id))
        {
            _logger.LogDebug("FinFold: '{Name}' is already in collection {Collection}", replacement.Name, collection.Name);
            return;
        }

        // Same stale-cache problem as playlists: AddToCollectionAsync appends to the in-memory list,
        // which may still hold the deleted item, or be unloaded (empty) and wipe the collection.
        // Keep non-manual links (shortcuts) as they are; take manual links from the database.
        var shortcuts = collection.LinkedChildrenLoaded
            ? collection.LinkedChildren.Where(lc => lc.Type != LinkedChildType.Manual).ToArray()
            : [];
        collection.LinkedChildren =
        [
            .. live.Select(id => new LinkedChild { ItemId = id, Type = LinkedChildType.Manual }),
            .. shortcuts,
        ];

        await _collectionManager.AddToCollectionAsync(collection.Id, [replacement.Id]).ConfigureAwait(false);
        _snapshot.Refresh(collection.Id);

        // Collections are sorted by Jellyfin, so the position is only kept for the record.
        _history?.RecordPlaylistRepair(new PlaylistRepairRecord
        {
            TimeUtc = DateTime.UtcNow,
            Outcome = PlaylistRepairOutcome.Restored,
            PlaylistId = collection.Id,
            Container = RepairContainer.Collection,
            PlaylistName = collection.Name,
            Position = orphan.Position + 1,
            ItemName = replacement.Name,
            OldItemId = orphan.OldItemId,
            NewItemId = replacement.Id,
            NewItemPath = replacement.Path,
            RemovedUtc = orphan.RemovedUtc,
        });

        _logger.LogInformation("FinFold: restored '{Name}' in collection '{Collection}' (was {Old}, now {New})", replacement.Name, collection.Name, orphan.OldItemId, replacement.Id);
    }

    private static bool TryParseEpisode(string nameKey, out int season, out int episode)
    {
        // NameKey for episodes is "|ep|<series>|<season>|<episode>"
        season = episode = 0;
        var parts = nameKey.Split('|');
        return parts.Length == 5 && parts[1] == "ep"
            && int.TryParse(parts[3], out season)
            && int.TryParse(parts[4], out episode);
    }

    private void LoadOrphans()
    {
        try
        {
            if (File.Exists(_orphanFile))
            {
                _orphans = JsonSerializer.Deserialize<List<OrphanedEntry>>(File.ReadAllText(_orphanFile), _json) ?? [];
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FinFold: could not read {File}; starting with no pending playlist entries", _orphanFile);
            _orphans = [];
        }
    }

    private void SaveOrphans()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_orphanFile)!);
            File.WriteAllText(_orphanFile, JsonSerializer.Serialize(_orphans, _json));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FinFold: could not save {File}", _orphanFile);
        }
    }
}
