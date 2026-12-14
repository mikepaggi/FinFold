#!/usr/bin/env python3
"""Add one FinFold release to a Jellyfin plugin repository manifest (manifest.json).

Jellyfin reads the manifest as a JSON array of plugins. Each plugin lists its versions, newest first, and each
version points at a zip (sourceUrl) with the zip's MD5 checksum. Jellyfin offers the newest version whose
targetAbi is not newer than the server.

Usage:
  update_manifest.py --manifest manifest.json --meta meta.json --zip FinFold_1.2.3.4.zip --source-url URL
"""
import argparse
import hashlib
import json
import os
import sys

PLUGIN_FIELDS = ("guid", "name", "description", "overview", "owner", "category", "imageUrl")


def version_key(version):
    try:
        return tuple(int(part) for part in version.split("."))
    except ValueError:
        sys.exit(f"Version '{version}' is not in the form 1.2.3.4")


def md5_of(path):
    digest = hashlib.md5()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 16), b""):
            digest.update(chunk)
    return digest.hexdigest()


def update(manifest, meta, checksum, source_url):
    for field in ("guid", "name", "version", "targetAbi"):
        if not meta.get(field):
            sys.exit(f"meta.json has no '{field}'")
    version_key(meta["version"])

    plugin = next((p for p in manifest if p.get("guid", "").lower() == meta["guid"].lower()), None)
    if plugin is None:
        plugin = {"versions": []}
        manifest.append(plugin)

    # Plugin details always follow the latest meta.json.
    for field in PLUGIN_FIELDS:
        if meta.get(field):
            plugin[field] = meta[field]

    entry = {
        "version": meta["version"],
        "changelog": meta.get("changelog", ""),
        "targetAbi": meta["targetAbi"],
        "sourceUrl": source_url,
        "checksum": checksum,
        "timestamp": meta.get("timestamp", ""),
    }
    versions = [v for v in plugin.get("versions", []) if v.get("version") != meta["version"]]
    versions.append(entry)
    versions.sort(key=lambda v: version_key(v["version"]), reverse=True)
    plugin["versions"] = versions
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--manifest", required=True, help="manifest.json to update (created if missing)")
    parser.add_argument("--meta", required=True, help="the release's meta.json")
    parser.add_argument("--zip", required=True, help="the release zip")
    parser.add_argument("--source-url", required=True, help="where Jellyfin downloads the zip")
    args = parser.parse_args()

    manifest = []
    if os.path.exists(args.manifest):
        with open(args.manifest, encoding="utf-8") as handle:
            manifest = json.load(handle)
        if not isinstance(manifest, list):
            sys.exit(f"{args.manifest} is not a JSON array")

    with open(args.meta, encoding="utf-8") as handle:
        meta = json.load(handle)

    update(manifest, meta, md5_of(args.zip), args.source_url)

    with open(args.manifest, "w", encoding="utf-8") as handle:
        json.dump(manifest, handle, indent=2)
        handle.write("\n")
    print(f"{args.manifest}: {meta['name']} {meta['version']} added")


if __name__ == "__main__":
    main()
