namespace FinFold.Configuration;

/// <summary>Playlist settings.</summary>
public partial class PluginConfiguration
{
    /// <summary>Gets or sets a value indicating whether lost playlist entries are restored automatically.</summary>
    public bool PlaylistGuardEnabled { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether lost collection entries are restored automatically.</summary>
    public bool CollectionGuardEnabled { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether a name match is enough when an item has no provider ids.</summary>
    public bool PlaylistAllowNameOnlyMatch { get; set; } = true;

    /// <summary>Gets or sets how many days a lost entry waits for its replacement file.</summary>
    public int PlaylistOrphanRetentionDays { get; set; } = 30;
}
