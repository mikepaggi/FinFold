using System;
using MediaBrowser.Model.Plugins;

namespace FinFold.Configuration;

/// <summary>
/// FinFold settings. Partial so other parts of the plugin (for example playlists) can add their own options.
/// </summary>
public partial class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether duplicates are merged automatically after library scans.</summary>
    public bool MergeAfterLibraryScan { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether duplicates are merged shortly after new items are added.</summary>
    public bool MergeWhenItemsAdded { get; set; } = true;

    /// <summary>Gets or sets how long to wait after the last added item before merging (lets a batch of adds settle).</summary>
    public int ItemAddedDelaySeconds { get; set; } = 60;

    /// <summary>
    /// Gets or sets a value indicating whether movies and episodes keep their original "date added" when a copy is
    /// merged in or their file is replaced, so they don't show up again under "Recently added" / "Latest".
    /// </summary>
    public bool KeepOriginalDateAdded { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether movies are merged.</summary>
    public bool MergeMovies { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether episodes are merged.</summary>
    public bool MergeEpisodes { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether items with no matching provider id may be matched on
    /// normalized title plus year (movies) or series + title (episodes). Off by default: titles alone are risky.
    /// </summary>
    public bool MatchOnTitleWhenNoProviderIds { get; set; }

    /// <summary>Gets or sets a value indicating whether only items in the same library are merged.</summary>
    public bool OnlyMergeWithinSameLibrary { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether FinFold only logs what it would merge.</summary>
    public bool DryRun { get; set; }

    /// <summary>Gets or sets folder paths whose items FinFold never touches.</summary>
    public string[] ExcludedPaths { get; set; } = Array.Empty<string>();
}
