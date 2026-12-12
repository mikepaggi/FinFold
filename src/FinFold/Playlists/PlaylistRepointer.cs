using System;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;

namespace FinFold.Playlists;

/// <summary>
/// Moves playlist (and collection) entries from one item to another.
/// </summary>
public interface IPlaylistRepointer
{
    /// <summary>
    /// Repoints every playlist entry for <paramref name="fromItemId"/> to <paramref name="toItemId"/>.
    /// Call this before deleting or hiding a duplicate: Jellyfin drops the playlist rows of a
    /// deleted item. Not needed after /Videos/MergeVersions, which already does it.
    /// </summary>
    /// <param name="fromItemId">The duplicate being merged away.</param>
    /// <param name="toItemId">The item that stays.</param>
    /// <returns>A task.</returns>
    Task RepointAsync(Guid fromItemId, Guid toItemId);
}

/// <inheritdoc />
public sealed class PlaylistRepointer : IPlaylistRepointer
{
    private readonly ILibraryManager _libraryManager;
    private readonly PlaylistSnapshot _snapshot;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistRepointer"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="snapshot">The playlist snapshot.</param>
    public PlaylistRepointer(ILibraryManager libraryManager, PlaylistSnapshot snapshot)
    {
        _libraryManager = libraryManager;
        _snapshot = snapshot;
    }

    /// <inheritdoc />
    public async Task RepointAsync(Guid fromItemId, Guid toItemId)
    {
        if (fromItemId.Equals(toItemId))
        {
            return;
        }

        var affected = _snapshot.FindEntries(fromItemId);

        // Built into Jellyfin 12: updates the database rows (dropping the old entry where the
        // playlist already has the target) and re-saves playlist metadata files.
        await _libraryManager.RerouteLinkedChildReferencesAsync(fromItemId, toItemId).ConfigureAwait(false);

        foreach (var (playlistId, _) in affected)
        {
            _snapshot.Refresh(playlistId);
        }
    }
}
