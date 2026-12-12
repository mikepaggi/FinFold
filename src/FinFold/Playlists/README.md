# FinFold playlists

Why playlists break (Jellyfin 12.4 source):

- A playlist entry is a row in the `LinkedChildren` table pointing at one item **id**.
  An item's id comes from its file path, so a replaced or upgraded file with a different
  name becomes a brand new item.
- When the old item is deleted, `ItemPersistenceService.DeleteItem` deletes its
  `LinkedChildren` rows *before* `ItemRemoved` fires. The entry silently vanishes.
- Jellyfin already reroutes entries in two cases: `POST /Videos/MergeVersions` and
  deleting a member of a version group. Audio and plain file swaps are not covered.

What this folder does:

- `PlaylistSnapshot` keeps an in-memory copy of every playlist's entries (rebuilt at
  startup, on every playlist change, and by the scheduled task) so we still know where a
  removed item sat.
- `PlaylistGuard` turns each lost entry into an "orphan" (saved to
  `<data>/finfold/playlist-orphans.json`) and puts it back at the same position when a
  matching item appears: shared IMDb/TMDb/TVDb/MusicBrainz id first, then name + year
  (movies), series + season + episode (episodes), or title + album + artist (music).
  Merged alternates are mapped to their primary version. Name-only matches with more
  than one candidate are skipped. Orphans expire after 30 days.
- `IPlaylistRepointer.RepointAsync(from, to)` for merges done outside MergeVersions.
- Scheduled task "Repair playlists" (category FinFold, every 6 hours).

Hook-up: call `PlaylistServices.Register(serviceCollection)` from the plugin's
`IPluginServiceRegistrator`. Options live in `PlaylistGuardOptions` (defaults only for now).
