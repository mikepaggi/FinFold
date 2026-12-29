# FinFold test kit

A throwaway Jellyfin 12.4 in Docker with FinFold installed, a few tiny duplicate videos and a test
playlist, so you can try FinFold without touching your real server. All you need is Docker Desktop:
the plugin is built inside a .NET 10 SDK container, and the sample videos are made with the ffmpeg
that ships in the Jellyfin image.

Everything the kit creates stays in `test-kit/data` (Jellyfin's config, cache and media) and
`test-kit/build` (the built plugin). Both are git-ignored. `./kit.sh reset` deletes them.

## Start

```sh
cd test-kit
./kit.sh start
```

This builds FinFold from your current checkout (so check out a PR branch first to test that branch),
installs it into `data/config/plugins/FinFold_<version>`, makes the sample media, starts Jellyfin, runs
the first-run wizard, adds a Movies and a Shows library, scans them, and creates the test playlist.
The first run downloads the Docker images (about 1.5 GB in all) and takes a few minutes; later runs
take under a minute.

Then open <http://localhost:8096> and sign in as **admin** / **finfold**.

Options:

- `./kit.sh start --zip path/to/FinFold_0.1.0.0.zip` installs a release zip instead of building.
- `./kit.sh start --no-build` reuses the last build.
- `KIT_PORT=8097 ./kit.sh start` if port 8096 is taken. Use the same `KIT_PORT` for the other commands.
- `JELLYFIN_IMAGE=jellyfin/jellyfin:12 ./kit.sh start` to try another Jellyfin image (default `jellyfin/jellyfin:12.4`).

Running `start` again rebuilds and reinstalls the plugin and keeps the libraries, playlist and
settings. To start completely fresh: `./kit.sh reset`, then `./kit.sh start`.

## When you're done

Jellyfin keeps running in the background until you stop it. It does not stop on its own when a test
finishes, but it never starts by itself either (`restart: "no"`), so after quitting Docker Desktop or
restarting the Mac it stays off until the next `./kit.sh start`.

- `./kit.sh stop` stops the container and keeps the libraries, playlist and settings for next time.
- `./kit.sh reset` stops it and deletes everything the kit made (`data` and `build`).
- To also free the disk space of the Docker images (about 1.5 GB), delete `jellyfin/jellyfin:12.4`,
  `mcr.microsoft.com/dotnet/sdk:10.0` and `python:3.13-alpine` in Docker Desktop, Images.

## What's in the sample library

| Title | Files | What it tests |
| --- | --- | --- |
| Big Buck Bunny (2008) | 1080p and 720p, in two different folders, same TMDB id | duplicate movie |
| FinFold Test Show S01E01 | 1080p and 720p, in `Season 01` and `Season 1` | duplicate episode |
| FinFold Test Show S01E02 | one file | left alone |
| Sintel (2010) | one file | left alone, then used for the file swap test |

The playlist **FinFold kit playlist** has 4 entries: the **720p** copies of the two duplicates (the
copies a merge hides behind the 1080p ones), plus S01E02 and Sintel.

The videos are 5 second test patterns. If the Mac is online, Jellyfin may also fetch posters and
titles for Big Buck Bunny and Sintel. The test show is made up, so it gets no metadata.

## Test checklist

FinFold is installed with **Dry run on**, so nothing is merged until you turn it off.

1. **Plugin loaded.** `./kit.sh status` shows `FinFold <version>: Active` and `Dry run: ON`.
   In the web UI: Dashboard, Plugins, FinFold opens the settings page.
2. **Duplicates show twice.** In the Movies library you see Big Buck Bunny twice. `./kit.sh status`
   lists 6 items, each with 1 version.
3. **Dry run.** The setup scan already ran FinFold in dry run. `./kit.sh logs` shows two lines
   `FinFold dry run, would merge: ...` (Big Buck Bunny and S01E01) and `0 groups merged`.
   Nothing changed in the library.
4. **History page** (version 0.2 and later). Dashboard, FinFold history shows the dry run with the
   two groups it would merge. `./kit.sh status` also prints the latest history.
5. **Merge for real.** Turn Dry run off (settings page, or `./kit.sh dryrun off`), then run
   Dashboard, Scheduled Tasks, FinFold, "Merge duplicate media" (or `./kit.sh merge`).
   - Big Buck Bunny now shows once, with a version picker (1080p and 720p). Same for S01E01.
   - `./kit.sh status` shows 4 items, two of them with `[2 versions]`.
   - `./kit.sh logs` shows `FinFold merged 2 copies of ...` twice.
6. **Playlist survives the merge.** Open FinFold kit playlist: still 4 entries in the same order,
   and the Big Buck Bunny and S01E01 entries now point at the merged items (1080p paths in
   `./kit.sh status`). Play one of them to be sure.
7. **Playlist survives a replaced file.** `./kit.sh replace` renames Sintel's file to
   `... - upgraded <time>.mkv`, which Jellyfin treats as a brand new item, and scans.
   - The playlist still has 4 entries, and Sintel is still 4th, pointing at the new file.
   - `./kit.sh logs` shows `FinFold: restored 'Sintel ...' in playlist ...`.
   - On 0.2 and later the history page lists the playlist repair.
   - On 0.5 and later, with Dry run off, Sintel keeps its date added (Edit metadata shows it) and
     `./kit.sh logs` shows `FinFold kept the date added of Sintel ...`.
8. **Undo.** Open Big Buck Bunny, three-dot menu, "Split versions". Both copies show again. With
   "Merge after every library scan" on, the next scan (`./kit.sh scan`) merges them again.
9. **New duplicates get merged on their own** (optional). Copy a movie folder under
   `test-kit/data/media/movies` to a new folder name, then `./kit.sh scan`. FinFold merges it after
   the scan (or about 15 seconds after it is added, if real-time monitoring catches it).

If something looks wrong, `./kit.sh logs` shows FinFold's log lines, and the full logs are in
`test-kit/data/config/log`.

## Commands

| Command | What it does |
| --- | --- |
| `./kit.sh start` | build, install, make media, start Jellyfin, set it up |
| `./kit.sh status` | plugin state, items and versions, the playlist, recent history |
| `./kit.sh dryrun on` / `off` | switch FinFold's Dry run setting |
| `./kit.sh merge` | run "Merge duplicate media" now |
| `./kit.sh scan` | scan the libraries (FinFold runs after every scan) |
| `./kit.sh replace` | swap Sintel's file for an "upgraded" one and scan |
| `./kit.sh repair` | run "Repair playlists" now |
| `./kit.sh logs` | FinFold lines from the latest Jellyfin log |
| `./kit.sh restart` | restart Jellyfin |
| `./kit.sh stop` | stop Jellyfin, keep everything |
| `./kit.sh reset` | stop Jellyfin and delete `data` and `build` |

## Differences from a real server

- The kit's FinFold starts with Dry run on and a 15 second "new items" delay instead of 60, so tests
  go faster. A fresh install on your real server uses the normal defaults (Dry run off).
- The sample files carry their TMDB id in the folder and file names, so matching works even
  offline. On your real server the ids usually come from metadata downloads.
