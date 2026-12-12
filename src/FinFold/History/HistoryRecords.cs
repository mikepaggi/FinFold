using System;
using System.Collections.Generic;

namespace FinFold.History;

/// <summary>What started a merge pass.</summary>
public enum MergeTrigger
{
    /// <summary>End of a library scan.</summary>
    LibraryScan,

    /// <summary>New items were added (real-time monitoring).</summary>
    NewItems,

    /// <summary>The "Merge duplicate media" scheduled task, run by hand or on a schedule.</summary>
    ScheduledTask,
}

/// <summary>What happened to a playlist entry.</summary>
public enum PlaylistRepairOutcome
{
    /// <summary>The entry was put back, pointing at the replacement item.</summary>
    Restored,

    /// <summary>No replacement showed up within the retention window, so the entry was dropped.</summary>
    GaveUp,
}

/// <summary>One item, as it looked when FinFold touched it.</summary>
public sealed class ItemRef
{
    /// <summary>Gets or sets the item id.</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the item name.</summary>
    public string? Name { get; set; }

    /// <summary>Gets or sets the file path.</summary>
    public string? Path { get; set; }
}

/// <summary>Summary of one merge pass.</summary>
public sealed class MergeRunRecord
{
    /// <summary>Gets or sets when the pass finished.</summary>
    public DateTime FinishedUtc { get; set; }

    /// <summary>Gets or sets what started it.</summary>
    public MergeTrigger Trigger { get; set; }

    /// <summary>Gets or sets a value indicating whether Dry run was on.</summary>
    public bool DryRun { get; set; }

    /// <summary>Gets or sets how many items were checked.</summary>
    public int Scanned { get; set; }

    /// <summary>Gets or sets how many duplicate groups were merged (or would be, in a dry run).</summary>
    public int GroupsMerged { get; set; }

    /// <summary>Gets or sets how many copies were folded into another item.</summary>
    public int ItemsFolded { get; set; }

    /// <summary>Gets or sets how many look-alike groups were skipped because their provider ids differ.</summary>
    public int Conflicts { get; set; }

    /// <summary>Gets or sets how many merges failed.</summary>
    public int Failed { get; set; }
}

/// <summary>One group of duplicates that was merged (or would be, in a dry run).</summary>
public sealed class MergeRecord
{
    /// <summary>Gets or sets when it happened.</summary>
    public DateTime TimeUtc { get; set; }

    /// <summary>Gets or sets what started the pass.</summary>
    public MergeTrigger Trigger { get; set; }

    /// <summary>Gets or sets a value indicating whether this was only a dry run.</summary>
    public bool DryRun { get; set; }

    /// <summary>Gets or sets a value indicating whether the merge failed.</summary>
    public bool Failed { get; set; }

    /// <summary>Gets or sets the error message, when it failed.</summary>
    public string? Error { get; set; }

    /// <summary>Gets or sets "Movie" or "Episode".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Gets or sets the item the others became versions of.</summary>
    public ItemRef Primary { get; set; } = new();

    /// <summary>Gets or sets the items folded into the primary.</summary>
    public List<ItemRef> Merged { get; set; } = [];
}

/// <summary>What kind of list an entry was put back into.</summary>
public enum RepairContainer
{
    /// <summary>A playlist (order matters).</summary>
    Playlist,

    /// <summary>A collection (box set).</summary>
    Collection,
}

/// <summary>A playlist entry FinFold put back (or gave up on).</summary>
public sealed class PlaylistRepairRecord
{
    /// <summary>Gets or sets when it happened.</summary>
    public DateTime TimeUtc { get; set; }

    /// <summary>Gets or sets the outcome.</summary>
    public PlaylistRepairOutcome Outcome { get; set; }

    /// <summary>Gets or sets the playlist id.</summary>
    public Guid PlaylistId { get; set; }

    /// <summary>Gets or sets whether <see cref="PlaylistId"/> is a playlist or a collection.</summary>
    public RepairContainer Container { get; set; }

    /// <summary>Gets or sets the playlist name.</summary>
    public string? PlaylistName { get; set; }

    /// <summary>Gets or sets the one-based position of the entry.</summary>
    public int Position { get; set; }

    /// <summary>Gets or sets the name of the item that was removed.</summary>
    public string? ItemName { get; set; }

    /// <summary>Gets or sets the id of the item that was removed.</summary>
    public Guid OldItemId { get; set; }

    /// <summary>Gets or sets the id of the replacement, when restored.</summary>
    public Guid? NewItemId { get; set; }

    /// <summary>Gets or sets the path of the replacement, when restored.</summary>
    public string? NewItemPath { get; set; }

    /// <summary>Gets or sets when the original item was removed.</summary>
    public DateTime RemovedUtc { get; set; }
}

/// <summary>Everything in the history file.</summary>
public sealed class HistoryData
{
    /// <summary>Gets or sets the merge passes, newest first.</summary>
    public List<MergeRunRecord> Runs { get; set; } = [];

    /// <summary>Gets or sets the merges, newest first.</summary>
    public List<MergeRecord> Merges { get; set; } = [];

    /// <summary>Gets or sets the playlist repairs, newest first.</summary>
    public List<PlaylistRepairRecord> PlaylistRepairs { get; set; } = [];
}
