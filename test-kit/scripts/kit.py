"""FinFold test kit helper. Runs in a small Python container next to the throwaway Jellyfin.

Commands:
  setup            first-run wizard, admin user, Movies + Shows libraries, first scan, test playlist
  status           plugin state, movies/episodes and their versions, the test playlist, recent FinFold history
  scan             start a library scan and wait for it (FinFold runs right after it)
  merge            run FinFold's "Merge duplicate media" task now and wait for it
  repair           run FinFold's "Repair playlists" task now and wait for it
  dryrun on|off    switch FinFold's Dry run setting
  replace          simulate an upgraded file: rename Sintel to a new file name, then scan

Only the Python standard library is used.
"""

import json
import os
import sys
import time
import urllib.error
import urllib.parse
import urllib.request

URL = os.environ.get("JELLYFIN_URL", "http://jellyfin:8096").rstrip("/")
USER = os.environ.get("KIT_USER", "admin")
PASSWORD = os.environ.get("KIT_PASSWORD", "finfold")
PLUGIN_ID = "f00105b8-1aa4-49fe-9ee6-0c1de78d4323"
PLAYLIST_NAME = "FinFold kit playlist"
AUTH = 'MediaBrowser Client="FinFold kit", Device="test-kit", DeviceId="finfold-test-kit", Version="1.0"'

_token = None
_user_id = None


class ApiError(Exception):
    def __init__(self, status, body):
        super().__init__(f"HTTP {status}: {body[:300]}")
        self.status = status


def api(method, path, body=None, query=None, auth=True):
    url = URL + path
    if query:
        url += "?" + urllib.parse.urlencode(query, doseq=True)
    header = AUTH + (f', Token="{_token}"' if auth and _token else "")
    data = None
    req = urllib.request.Request(url, method=method)
    req.add_header("Authorization", header)
    if body is not None:
        data = json.dumps(body).encode()
        req.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(req, data=data, timeout=60) as resp:
            raw = resp.read()
    except urllib.error.HTTPError as e:
        raise ApiError(e.code, e.read().decode(errors="replace")) from None
    if not raw:
        return None
    try:
        return json.loads(raw)
    except ValueError:
        return raw.decode(errors="replace")


def wait_for_server(timeout=180):
    deadline = time.time() + timeout
    while time.time() < deadline:
        try:
            info = api("GET", "/System/Info/Public", auth=False)
            if isinstance(info, dict) and info.get("Version"):
                return info
        except (ApiError, OSError):
            pass
        time.sleep(2)
    sys.exit(f"Jellyfin did not answer at {URL} within {timeout} s. Try: ./kit.sh logs")


def login():
    global _token, _user_id
    try:
        res = api("POST", "/Users/AuthenticateByName", {"Username": USER, "Pw": PASSWORD}, auth=False)
    except ApiError as e:
        sys.exit(f"Could not sign in as {USER}: {e}. Did ./kit.sh start finish its setup?")
    _token = res["AccessToken"]
    _user_id = res["User"]["Id"]


def run_wizard():
    print("Running the first-run wizard (user admin / finfold)")
    api("POST", "/Startup/Configuration",
        {"UICulture": "en-US", "MetadataCountryCode": "US", "PreferredMetadataLanguage": "en"}, auth=False)
    api("GET", "/Startup/User", auth=False)
    api("POST", "/Startup/User", {"Name": USER, "Password": PASSWORD}, auth=False)
    try:
        api("POST", "/Startup/RemoteAccess", {"EnableRemoteAccess": True, "EnableAutomaticPortMapping": False}, auth=False)
    except ApiError:
        pass
    api("POST", "/Startup/Complete", auth=False)


def ensure_library(name, collection_type, path):
    existing = api("GET", "/Library/VirtualFolders") or []
    if any(f.get("Name") == name for f in existing):
        return
    print(f"Adding library {name} -> {path}")
    api("POST", "/Library/VirtualFolders",
        {"LibraryOptions": {"EnableRealtimeMonitor": True, "PathInfos": [{"Path": path}]}},
        query={"name": name, "collectionType": collection_type, "refreshLibrary": "false"})


def tasks():
    return api("GET", "/ScheduledTasks", query={"isHidden": "false"}) or []


def find_task(key):
    for t in tasks():
        if t.get("Key") == key:
            return t
    return None


def last_end(task):
    return ((task or {}).get("LastExecutionResult") or {}).get("EndTimeUtc")


def wait_task(key, before_end, label, timeout=600):
    deadline = time.time() + timeout
    shown = None
    while time.time() < deadline:
        t = find_task(key)
        if t is None:
            sys.exit(f"Task {key} not found. Is the FinFold plugin loaded? Run ./kit.sh status")
        state = t.get("State")
        if state == "Running":
            pct = t.get("CurrentProgressPercentage")
            msg = f"  {label}: {pct:.0f}%" if isinstance(pct, (int, float)) else f"  {label}: running"
            if msg != shown:
                print(msg)
                shown = msg
        elif state == "Idle" and last_end(t) and last_end(t) != before_end:
            result = t["LastExecutionResult"].get("Status")
            print(f"  {label}: done ({result})")
            return
        time.sleep(2)
    sys.exit(f"{label} did not finish within {timeout} s")


def run_task(key, label):
    t = find_task(key)
    if t is None:
        sys.exit(f"Task {key} not found. Is the FinFold plugin loaded? Run ./kit.sh status")
    before = last_end(t)
    api("POST", f"/ScheduledTasks/Running/{t['Id']}")
    wait_task(key, before, label)


def scan():
    before = last_end(find_task("RefreshLibrary"))
    print("Scanning libraries")
    api("POST", "/Library/Refresh")
    wait_task("RefreshLibrary", before, "Library scan")
    # FinFold's post-scan merge runs as part of the scan; give the item-added watcher a moment too.
    time.sleep(3)


def videos(include_alternates=False):
    query = {
        "Recursive": "true",
        "IncludeItemTypes": ["Movie", "Episode"],
        "Fields": "Path,MediaSources,ProviderIds",
        "SortBy": "SortName",
        "userId": _user_id,
    }
    items = api("GET", "/Items", query=query)["Items"]
    return items


def find_playlist():
    res = api("GET", "/Items", query={"Recursive": "true", "IncludeItemTypes": "Playlist", "userId": _user_id})
    for p in res["Items"]:
        if p.get("Name") == PLAYLIST_NAME:
            return p
    return None


def ensure_playlist():
    if find_playlist():
        return
    items = videos()
    if not items:
        print("No movies or episodes found yet, skipping the test playlist")
        return
    # One entry per title, and for the duplicated titles pick the 720p copy: that is the copy the merge
    # hides behind the 1080p one, so its playlist entry has to be moved for the playlist to keep working.
    keep_out = ("Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].mkv",
                "Season 01/FinFold Test Show S01E01.mkv")
    ids = [i["Id"] for i in items if not (i.get("Path") or "").endswith(keep_out)]
    api("POST", "/Playlists", {"Name": PLAYLIST_NAME, "Ids": ids, "UserId": _user_id, "MediaType": "Video"})
    print(f"Created playlist '{PLAYLIST_NAME}' with {len(ids)} entries (the 720p copies of the duplicates)")


def plugin_info():
    for p in api("GET", "/Plugins") or []:
        if p.get("Id", "").replace("-", "").lower() == PLUGIN_ID.replace("-", ""):
            return p
    return None


def get_config():
    return api("GET", f"/Plugins/{PLUGIN_ID}/Configuration")


def describe(item):
    name = item.get("Name")
    if item.get("Type") == "Episode":
        name = f"{item.get('SeriesName')} S{item.get('ParentIndexNumber', 0):02d}E{item.get('IndexNumber', 0):02d} {name}"
    elif item.get("ProductionYear"):
        name = f"{name} ({item['ProductionYear']})"
    return name


def short_path(path):
    return (path or "?").replace("/media/", "")


def status():
    info = wait_for_server(30)
    login()
    print(f"Jellyfin {info.get('Version')} at http://localhost:{os.environ.get('KIT_PORT', '8096')}  (user {USER} / {PASSWORD})")
    plugin = plugin_info()
    if plugin is None:
        print("FinFold: NOT LOADED. Check ./kit.sh logs for plugin errors.")
        return
    print(f"FinFold {plugin.get('Version')}: {plugin.get('Status')}")
    try:
        cfg = get_config()
        print(f"  Dry run: {'ON (only logs)' if cfg.get('DryRun') else 'off (merges for real)'}")
    except ApiError:
        pass

    print("\nMovies and episodes as Jellyfin lists them (a merged item shows once, with several versions):")
    for item in videos():
        sources = item.get("MediaSources") or []
        print(f"  - {describe(item)}  [{len(sources)} version{'s' if len(sources) != 1 else ''}]")
        for s in sources:
            print(f"      {short_path(s.get('Path'))}")

    pl = find_playlist()
    if pl:
        entries = api("GET", f"/Playlists/{pl['Id']}/Items", query={"userId": _user_id, "Fields": "Path"})["Items"]
        print(f"\nPlaylist '{PLAYLIST_NAME}' ({len(entries)} entries):")
        for e in entries:
            print(f"  {describe(e)}  ->  {short_path(e.get('Path'))}")
    else:
        print(f"\nPlaylist '{PLAYLIST_NAME}' not found")

    try:
        history = api("GET", "/FinFold/History")
    except ApiError:
        history = None  # this build has no history page (added in 0.2)
    if isinstance(history, dict):
        runs = history.get("Runs") or []
        merges = history.get("Merges") or []
        repairs = history.get("PlaylistRepairs") or []
        print(f"\nFinFold history: {len(runs)} runs, {len(merges)} merges, {len(repairs)} playlist repairs (latest 5 each)")
        for r in runs[:5]:
            print(f"  run {r.get('FinishedUtc', '')[:19]} {r.get('Trigger')}{' DRY RUN' if r.get('DryRun') else ''}: "
                  f"{r.get('Scanned')} checked, {r.get('GroupsMerged')} merged, {r.get('Conflicts')} conflicts, {r.get('Failed')} failed")
        for m in merges[:5]:
            names = ", ".join(short_path(x.get("Path")) for x in m.get("Merged") or [])
            print(f"  merge {m.get('TimeUtc', '')[:19]}{' DRY RUN' if m.get('DryRun') else ''}: "
                  f"{short_path((m.get('Primary') or {}).get('Path'))} <- {names}")
        for p in repairs[:5]:
            print(f"  playlist {p.get('TimeUtc', '')[:19]} {p.get('Outcome')}: '{p.get('ItemName')}' in "
                  f"'{p.get('PlaylistName')}' #{p.get('Position')} -> {short_path(p.get('NewItemPath'))}")

def setup():
    info = wait_for_server()
    print(f"Jellyfin {info.get('Version')} is up")
    if not info.get("StartupWizardCompleted"):
        run_wizard()
    login()
    plugin = plugin_info()
    if plugin is None:
        print("WARNING: FinFold is not loaded. Run ./kit.sh logs to see why.")
    else:
        print(f"FinFold {plugin.get('Version')} is {plugin.get('Status')}")
    ensure_library("Movies", "movies", "/media/movies")
    ensure_library("Shows", "tvshows", "/media/shows")
    scan()
    ensure_playlist()


def set_dryrun(value):
    wait_for_server(30)
    login()
    cfg = get_config()
    cfg["DryRun"] = value
    api("POST", f"/Plugins/{PLUGIN_ID}/Configuration", cfg)
    print(f"Dry run is now {'ON' if value else 'off'}")


def replace():
    root = "/media/movies"
    folder = next((d for d in sorted(os.listdir(root)) if d.startswith("Sintel")), None)
    if folder is None:
        sys.exit("No Sintel folder found. Run ./kit.sh start first.")
    folder_path = os.path.join(root, folder)
    files = [f for f in os.listdir(folder_path) if f.endswith((".mkv", ".mp4"))]
    if not files:
        sys.exit("No Sintel video file found")
    old = files[0]
    stamp = time.strftime("%H%M%S")
    new = f"Sintel (2010) [tmdbid-45745] - upgraded {stamp}.mkv"
    os.rename(os.path.join(folder_path, old), os.path.join(folder_path, new))
    print(f"Replaced '{old}' with '{new}' (new file name, so Jellyfin sees a brand new item)")
    wait_for_server(30)
    login()
    scan()
    print("Now run ./kit.sh status and check that Sintel is still in the playlist, pointing at the new file.")


def main(argv):
    cmd = argv[1] if len(argv) > 1 else "status"
    if cmd == "setup":
        setup()
    elif cmd == "status":
        status()
    elif cmd == "scan":
        wait_for_server(30)
        login()
        scan()
    elif cmd == "merge":
        wait_for_server(30)
        login()
        run_task("FinFoldMergeDuplicates", "Merge duplicate media")
    elif cmd == "repair":
        wait_for_server(30)
        login()
        run_task("FinFoldRepairPlaylists", "Repair playlists")
    elif cmd == "dryrun" and len(argv) > 2 and argv[2] in ("on", "off"):
        set_dryrun(argv[2] == "on")
    elif cmd == "replace":
        replace()
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
