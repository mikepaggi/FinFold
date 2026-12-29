# FinFold

A Jellyfin 12 server plugin that folds duplicate movies and episodes into one item with several versions, the same
result as Jellyfin's built-in "Merge versions", but automatic.

## What it does

- **Finds duplicates.** Two movies are the same when they share a TMDB, IMDb or TVDB id. Two episodes are the same
  when they are in the same series (matched by the series' provider ids) and have the same season and episode number
  (and the same range, for two-part files like `S06E21E22` or `6x24-25`). Episodes are never matched on a shared
  episode provider id alone, because Jellyfin sometimes gives two different episodes the same episode record when a
  provider numbers them differently. An episode with no numbers can still match another unnumbered one by its id.
- **Checks file names before merging.** Items are skipped as conflicts, and shown on the history page with the reason,
  when they share one id but disagree on another (for example the same IMDb id but different TMDB ids), when their
  file names say different episodes (`S01E13` vs `S01E14`), or when their movie file names say a different title or
  year (`X-Men.mkv` vs `X-Men Apocalypse.mkv`). Year and release tags such as `1080p` or `BluRay` are ignored, so
  `Heat.1995.1080p.BluRay.mkv` and `Heat (1995).mkv` still match. Fix a skipped item with Jellyfin's "Identify".
- **Merges them** into one item with several versions, using the same steps as Jellyfin's `POST /Videos/MergeVersions`.
  That includes re-pointing playlist and collection entries from the hidden copy to the visible one, so playlists keep
  working.
- **Keeps duplicates out of "Recently added".** A merged movie or episode keeps the date its first copy was added, so
  adding a second copy (even a better one that becomes the main version) doesn't bring it back to the top of
  "Latest" / "Recently added" for your users. Groups merged earlier, by FinFold or by hand, are fixed on the next run.
  Limits: until the merge runs (right after the scan, or about a minute after real-time monitoring adds the file) the
  copy is a separate item and can briefly show as new; apps that already loaded the home screen keep showing it until
  they refresh; and notification or webhook plugins announce the new file the moment Jellyfin adds it.
- **Keeps the date added when a file is replaced.** Delete the old file and add a better one, or overwrite it in place,
  and the movie or episode keeps its original date instead of showing up as new. FinFold notes every date at the end of
  each run (in `<data>/finfold/dates.json`) and hands it to the replacement, which can arrive up to 30 days later. A
  replacement is recognized the same way as a duplicate. Versions that Jellyfin groups by itself in one folder share the
  earliest date too, and a show's "last episode added" date is corrected along with its episodes.
  Limits: this starts after FinFold's first run, so files replaced before that keep their new date (change it with
  "Edit metadata"); in a dry run dates are noted but not changed; and turning a merge trigger, movies or episodes off
  turns this off for them too. A date you change by hand is kept.
- **Keeps playlists and collections intact** when a file is replaced or upgraded under a new name. Jellyfin drops
  the old item from every playlist and collection when it removes it; FinFold remembers those entries and puts the new
  file back in the same playlists (at the same position) and collections once it shows up. It waits up to 30 days and
  also retries every 6 hours ("Repair playlists" scheduled task).
- **Runs automatically** at the end of every library scan, and a minute after new movies or episodes are added (for
  example by real-time monitoring) or after a new item's metadata arrives. It can also be run by hand from Dashboard, Scheduled Tasks, "Merge duplicate media".

## Settings

Dashboard, Plugins, FinFold:

| Setting | Default |
| --- | --- |
| Merge after every library scan | on |
| Merge when new items are added (and the delay) | on, 60 s |
| Movies / Episodes | both on |
| Only merge items in the same library | on |
| Keep the original date added (keeps merged and replaced files out of Recently added) | on |
| Match on title and year when an item has no provider id | off (riskier) |
| Folders to never touch | none |
| Dry run (only list what would be merged) | off |
| Keep playlist entries when a file is replaced | on |
| Keep collection entries when a file is replaced | on |
| Allow a name match when there is no provider id (playlists and collections) | on |
| Days to wait for a replacement file (playlists, collections and date added) | 30 |

Tip: turn on **Dry run** first, then open the history page and press **Preview next merge** before letting it merge
for real.

## History page

Dashboard, FinFold history (also linked from the settings page) shows:

- **Preview next merge**: what the next run would merge with the current settings, and which look-alikes it would
  skip. Nothing is changed.
- **Recent merge runs**: when each run happened, what started it (library scan, new items, scheduled task), whether it
  was a dry run, and how many items were checked, merged, skipped or failed.
- **Merged items**: which copy was kept as the main version and which were added as versions. With Dry run on, the
  latest dry run's list is shown, marked "Dry run, not merged".
- **Playlist and collection entries put back**: playlist or collection, position (playlists only), item and the new file, or "gave up" when no replacement showed up
  in time.
- **Playlist and collection entries waiting for a replacement**, and when FinFold gives up on each.

The history is saved in `<data>/finfold/history.json` (`/config/data/finfold/` in the official Docker image). It keeps
the last 500 merges, 500 playlist repairs and 100 runs, for up to 90 days. **Clear history** empties it. The page uses
admin-only endpoints: `GET /FinFold/History`, `GET /FinFold/Preview` and `DELETE /FinFold/History`.

To undo a merge, open the item in Jellyfin and use "Split versions".

## Install from the plugin repository

1. In Jellyfin, open Dashboard > Plugins > Repositories (Catalog > the gear icon on some versions) and add:
   - Name: `FinFold`
   - URL: `https://raw.githubusercontent.com/mikepaggi/FinFold/jellyfin-repo/manifest.json`
2. Open the Catalog, pick **FinFold** and **Install**.
3. Restart Jellyfin.

Jellyfin then offers new FinFold versions (and installs them automatically unless you turn that off). Switching from
a copy you installed by hand needs nothing extra; see [RELEASING.md](RELEASING.md) for how that works and how releases
are made.

## Install by hand

1. Build: `dotnet publish src/FinFold -c Release -o out` (needs the .NET 10 SDK).
2. Create a folder `plugins/FinFold_0.5.0.0` in Jellyfin's config directory (in the official Docker image that is
   `/config/plugins/`), and copy `out/FinFold.dll` and `meta.json` into it.
3. Restart Jellyfin.

`meta.json` says `targetAbi` 12.4.0.0, so the server must be 12.4 or newer.

## Try it locally

`test-kit/` runs a throwaway Jellyfin 12.4 in Docker with FinFold installed, sample duplicate videos and a
test playlist. Only Docker Desktop is needed: `cd test-kit && ./kit.sh start`. See [test-kit/README.md](test-kit/README.md)
for the step by step test checklist.

## Tests

```sh
dotnet test
```

The tests (in `tests/FinFold.Tests`) run without a Jellyfin server: the library, playlists and media
streams are faked in memory. They cover duplicate detection, merging (including which copy stays visible and that
playlist entries move to it), the merge pass and its settings, the date added of merged and replaced files, the playlist and collection guard (putting entries
back after a file is replaced), and the plugin wiring and settings page. GitHub Actions runs them on every pull request.

## Limits

- Merging works for videos only (movies and episodes). Music can't be merged as versions.
- If the same show is in the library twice as two separate series, the episodes are merged, but both series entries
  still show. Merging series is not supported by Jellyfin's versions feature.
- Items already grouped (alternate versions) and extras such as trailers are left alone.

## License

GPL-2.0, the same license as the Jellyfin server. The merge step follows Jellyfin's own `VideosController.MergeVersions`.
Thanks to [jellyfin-plugin-mergeversions](https://github.com/danieladov/jellyfin-plugin-mergeversions) for prior art.
