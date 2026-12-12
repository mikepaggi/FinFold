#!/usr/bin/env bash
# FinFold test kit: a throwaway Jellyfin 12 in Docker with FinFold installed and sample duplicates.
# Needs only Docker Desktop. Run ./kit.sh help for the commands.
set -euo pipefail

KIT_DIR="$(cd "$(dirname "$0")" && pwd)"
cd "$KIT_DIR"
export KIT_PORT="${KIT_PORT:-8096}"

compose() { docker compose -f "$KIT_DIR/docker-compose.yml" "$@"; }
kit() { compose run --rm -e KIT_PORT="$KIT_PORT" kit "$@"; }

usage() {
  cat <<EOF
Usage: ./kit.sh <command>

  start [--zip FILE] [--no-build]   build FinFold (or use a release zip), install it, make sample
                                    media, start Jellyfin on http://localhost:$KIT_PORT and set it up
  status                            show FinFold's state, items and versions, and the test playlist
  dryrun on|off                     switch FinFold's Dry run setting
  merge                             run FinFold's "Merge duplicate media" task now
  scan                              scan the libraries (FinFold runs after every scan)
  replace                           swap Sintel's file for an "upgraded" one, then scan
  repair                            run FinFold's "Repair playlists" task now
  logs                              show FinFold lines from the Jellyfin log
  restart                           restart Jellyfin (after changing the plugin by hand)
  stop                              stop Jellyfin (keeps everything)
  reset                             stop Jellyfin and delete ./data and ./build (start over)
EOF
}

version_of() { sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' "$1" | head -n 1; }

install_plugin() {
  local version
  version="$(version_of build/meta.json)"
  [ -n "$version" ] || { echo "Could not read the version from build/meta.json"; exit 1; }
  mkdir -p data/config/plugins/configurations
  rm -rf data/config/plugins/FinFold_*
  mkdir -p "data/config/plugins/FinFold_$version"
  cp build/FinFold.dll build/meta.json "data/config/plugins/FinFold_$version/"
  echo "Installed FinFold $version into data/config/plugins/FinFold_$version"

  # First install only: start with Dry run on and a short add delay, so nothing merges before you look.
  local cfg=data/config/plugins/configurations/FinFold.xml
  if [ ! -f "$cfg" ]; then
    cat > "$cfg" <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<PluginConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns:xsd="http://www.w3.org/2001/XMLSchema">
  <DryRun>true</DryRun>
  <ItemAddedDelaySeconds>15</ItemAddedDelaySeconds>
</PluginConfiguration>
XML
    echo "FinFold starts with Dry run ON (it only logs what it would merge)"
  fi
}

cmd_start() {
  local zip="" build=1
  while [ $# -gt 0 ]; do
    case "$1" in
      --zip) zip="${2:-}"; shift 2 ;;
      --no-build) build=0; shift ;;
      *) echo "Unknown option $1"; usage; exit 1 ;;
    esac
  done

  docker info >/dev/null 2>&1 || { echo "Docker is not running. Start Docker Desktop and try again."; exit 1; }
  mkdir -p build data/config data/cache data/media

  if [ -n "$zip" ]; then
    [ -f "$zip" ] || { echo "No such file: $zip"; exit 1; }
    rm -rf build/*
    unzip -o -j -q "$zip" '*FinFold.dll' '*meta.json' -d build
    echo "Using FinFold from $zip"
  elif [ "$build" = 1 ]; then
    echo "Building FinFold in a .NET 10 SDK container (the first build downloads the SDK image)"
    compose run --rm build
  elif [ ! -f build/FinFold.dll ]; then
    echo "--no-build was given but build/FinFold.dll does not exist yet"; exit 1
  fi

  local running=0
  if [ -n "$(compose ps -q jellyfin 2>/dev/null)" ]; then running=1; fi
  if [ "$running" = 1 ]; then compose stop jellyfin; fi
  install_plugin

  compose run --rm media
  compose up -d jellyfin
  kit setup
  echo
  echo "Ready: http://localhost:$KIT_PORT  (user admin, password finfold)"
  echo "Next: ./kit.sh status, then follow the checklist in test-kit/README.md"
  echo "Jellyfin keeps running until you run ./kit.sh stop (or ./kit.sh reset to delete everything)."
}

cmd_logs() {
  local dir=data/config/log
  [ -d "$dir" ] || { echo "No logs yet"; exit 0; }
  local latest
  latest="$(ls -t "$dir"/log_*.log 2>/dev/null | head -n 1 || true)"
  [ -n "$latest" ] || { echo "No logs yet"; exit 0; }
  echo "== FinFold lines in $latest"
  grep -E 'FinFold\.|PluginManager|Loaded plugin' "$latest" | tail -n "${LINES_TO_SHOW:-80}" || echo "(none yet)"
}

cmd_reset() {
  compose down --remove-orphans || true
  # Files in ./data may belong to the container's user, so delete them from inside a container.
  if [ -d data ] || [ -d build ]; then
    docker run --rm -v "$KIT_DIR:/kit" --entrypoint /bin/sh "${JELLYFIN_IMAGE:-jellyfin/jellyfin:12.4}" \
      -c 'rm -rf /kit/data /kit/build'
  fi
  echo "Kit reset. Run ./kit.sh start to begin again."
}

case "${1:-help}" in
  start) shift; cmd_start "$@" ;;
  status) kit status ;;
  dryrun) kit dryrun "${2:-}" ;;
  merge) kit merge ;;
  scan) kit scan ;;
  replace) kit replace ;;
  repair) kit repair ;;
  logs) cmd_logs ;;
  restart) compose restart jellyfin && kit status ;;
  stop) compose stop ;;
  reset) cmd_reset ;;
  help|-h|--help) usage ;;
  *) usage; exit 1 ;;
esac
