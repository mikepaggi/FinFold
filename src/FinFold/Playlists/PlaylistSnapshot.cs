using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;

namespace FinFold.Playlists;

/// <summary>
/// In-memory copy of which items sit where in every playlist and collection (box set).
/// Needed because Jellyfin deletes a removed item's playlist rows before it raises ItemRemoved,
/// so by the time we hear about a removal the server no longer knows which playlists held it.
/// </summary>
public sealed class PlaylistSnapshot
{
    private readonly ILibraryManager _libraryManager;
    private readonly ILinkedChildrenService _linkedChildren;
    private readonly object _lock = new();
    private Dictionary<Guid, Guid[]> _byPlaylist = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistSnapshot"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="linkedChildren">The linked children service.</param>
    public PlaylistSnapshot(ILibraryManager libraryManager, ILinkedChildrenService linkedChildren)
    {
        _libraryManager = libraryManager;
        _linkedChildren = linkedChildren;
    }

    /// <summary>Reads every playlist's and collection's entries from the database.</summary>
    /// <returns>The number of playlists and collections read.</returns>
    public int RebuildAll()
    {
        var playlistIds = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Playlist, BaseItemKind.BoxSet],
            Recursive = true,
        });

        var fresh = new Dictionary<Guid, Guid[]>(playlistIds.Count);
        foreach (var id in playlistIds)
        {
            fresh[id] = ReadLive(id);
        }

        lock (_lock)
        {
            _byPlaylist = fresh;
        }

        return fresh.Count;
    }

    /// <summary>Re-reads one playlist.</summary>
    /// <param name="playlistId">The playlist id.</param>
    public void Refresh(Guid playlistId)
    {
        var children = ReadLive(playlistId);
        lock (_lock)
        {
            _byPlaylist[playlistId] = children;
        }
    }

    /// <summary>Forgets a deleted playlist.</summary>
    /// <param name="playlistId">The playlist id.</param>
    public void Forget(Guid playlistId)
    {
        lock (_lock)
        {
            _byPlaylist.Remove(playlistId);
        }
    }

    /// <summary>Finds every playlist position that held an item.</summary>
    /// <param name="childId">The item id.</param>
    /// <returns>Playlist id and zero-based position pairs.</returns>
    public IReadOnlyList<(Guid PlaylistId, int Position)> FindEntries(Guid childId)
    {
        var result = new List<(Guid, int)>();
        lock (_lock)
        {
            foreach (var (playlistId, children) in _byPlaylist)
            {
                for (var i = 0; i < children.Length; i++)
                {
                    if (children[i].Equals(childId))
                    {
                        result.Add((playlistId, i));
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Reads a playlist's manual entries straight from the database, in order.</summary>
    /// <param name="playlistId">The playlist id.</param>
    /// <returns>The child ids.</returns>
    public Guid[] ReadLive(Guid playlistId)
        => _linkedChildren.GetLinkedChildrenIds(playlistId, (int)LinkedChildType.Manual).ToArray();
}
