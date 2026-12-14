# Releasing FinFold

Every release is built by GitHub Actions (`.github/workflows/release.yml`). It runs the tests, builds
`FinFold_<version>.zip` (just `FinFold.dll` and `meta.json`), publishes it as a GitHub Release, and adds the version to
the Jellyfin plugin repository manifest on the `jellyfin-repo` branch. Jellyfin servers that added the repository see
the new version in their Catalog.

Plugin repository URL (add it once in Jellyfin, Dashboard > Plugins > Repositories):

    https://raw.githubusercontent.com/mikepaggi/FinFold/jellyfin-repo/manifest.json

## Cut a release

1. **Bump the version** in a pull request, in both places, to the same four-part number (for example `0.5.0.0`):
   - `meta.json`: `version`, and write `changelog` (it becomes the release notes and the text Jellyfin shows).
   - `src/FinFold/FinFold.csproj`: `AssemblyVersion` and `FileVersion`.
   If FinFold now needs a newer Jellyfin, raise `targetAbi` in `meta.json` and the `Jellyfin.*` package versions in
   the csproj together.
2. **Merge the pull request** into `main`.
3. **Start the release**, either way:
   - On GitHub: **Actions > Release > Run workflow** (branch `main`) > **Run workflow**. It releases the version in
     `meta.json` and creates the tag `v<version>` itself.
   - Or from a terminal on an up-to-date `main`: `git tag v0.5.0.0 && git push origin v0.5.0.0`.
4. Wait for the run to go green (about two minutes). The release appears under **Releases**, and the manifest is
   updated a few minutes later (GitHub caches the raw file for up to 5 minutes).

The workflow refuses to release when the tag, `meta.json` and the csproj disagree, when the version was already
released, when the commit is not on `main`, or when a test fails. Nothing is published in those cases.

## On the Jellyfin server

- Jellyfin checks plugin repositories when the Catalog opens and in its daily "Update Plugins" scheduled task. With
  automatic updates on (the default for each plugin) it installs a new FinFold by itself; restart Jellyfin to load it.
- To update by hand: Dashboard > Plugins > Catalog > FinFold > Install, then restart.

### Switching from a hand-copied FinFold

You can keep the `FinFold_<version>` folder you copied into the plugins folder (`/var/lib/jellyfin/plugins` on the
host for the Docker setup). FinFold always has the same plugin id, so Jellyfin treats the repository build as the
same plugin:

- When a repository version is newer than the hand-copied one, installing it (or the automatic update) marks the old
  folder "Superseded", and Jellyfin deletes that folder on the next restart. Tested on Jellyfin 12.4.0.
- When it is the same version, Jellyfin shows FinFold as already installed and updates it with the next release.
- Settings (`plugins/configurations/FinFold.xml`) and the history (`data/finfold/history.json`) are kept.

Jellyfin must be able to delete the old folder, so it has to be owned by the user Jellyfin runs as (uid 128, group
4 in the Docker setup).

## If a release run fails halfway

If the GitHub Release was published but the manifest step failed, delete that release and its tag on GitHub
(Releases > the release > Delete, then `git push origin :refs/tags/v<version>`), and run the workflow again.
