using System;

namespace FinFold.Playlists;

/// <summary>
/// Playlist guard settings, read live from the plugin configuration (defaults if the plugin
/// instance is not available, e.g. in tests).
/// </summary>
public class PlaylistGuardOptions
{
    /// <summary>Gets a value indicating whether lost playlist entries are restored automatically.</summary>
    public virtual bool Enabled => Plugin.Instance?.Configuration.PlaylistGuardEnabled ?? true;

    /// <summary>Gets a value indicating whether collection (box set) entries are protected the same way.</summary>
    public virtual bool CollectionsEnabled => Plugin.Instance?.Configuration.CollectionGuardEnabled ?? true;

    /// <summary>Gets a value indicating whether a name/year (or series/season/episode) match is enough when no provider ids exist.</summary>
    public virtual bool AllowNameOnlyMatch => Plugin.Instance?.Configuration.PlaylistAllowNameOnlyMatch ?? true;

    /// <summary>Gets how long a lost entry waits for its replacement file before it is given up.</summary>
    public virtual int OrphanRetentionDays => Math.Max(1, Plugin.Instance?.Configuration.PlaylistOrphanRetentionDays ?? 30);
}
