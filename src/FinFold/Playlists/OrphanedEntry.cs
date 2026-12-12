using System;
using FinFold.History;

namespace FinFold.Playlists;

/// <summary>
/// A playlist entry whose item was removed from the library and is waiting for a replacement.
/// </summary>
public sealed class OrphanedEntry
{
    /// <summary>Gets or sets the playlist or collection id.</summary>
    public Guid PlaylistId { get; set; }

    /// <summary>Gets or sets whether <see cref="PlaylistId"/> is a playlist or a collection. Older saved entries are playlists.</summary>
    public RepairContainer Container { get; set; }

    /// <summary>Gets or sets the zero-based position the entry had in the playlist.</summary>
    public int Position { get; set; }

    /// <summary>Gets or sets the id of the removed item.</summary>
    public Guid OldItemId { get; set; }

    /// <summary>Gets or sets what the removed item was.</summary>
    public ItemFingerprint Fingerprint { get; set; } = new();

    /// <summary>Gets or sets when the item was removed.</summary>
    public DateTime RemovedUtc { get; set; }
}
