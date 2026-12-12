#!/usr/bin/env bash
# Runs inside the Jellyfin image (it ships ffmpeg). Makes a few 5 second test videos laid out
# so that Jellyfin does NOT group them by itself and FinFold has real duplicates to fold:
#   - Big Buck Bunny twice, in two different folders, 1080p and 720p, same TMDB id
#   - Sintel once (no duplicate, used for the "replace a file" playlist test)
#   - a small show whose episode 1 exists twice (two copies in separate season folders)
set -euo pipefail
FF=/usr/lib/jellyfin-ffmpeg/ffmpeg

make() { # make <file> <width> <height> <hue>
  local out="$1" w="$2" h="$3" hue="$4"
  if [ -f "$out" ]; then return; fi
  mkdir -p "$(dirname "$out")"
  "$FF" -hide_banner -loglevel error -y \
    -f lavfi -i "testsrc2=size=${w}x${h}:rate=24:duration=5,hue=h=${hue}" \
    -f lavfi -i "sine=frequency=440:duration=5" \
    -c:v libx264 -preset ultrafast -crf 35 -pix_fmt yuv420p -c:a aac -b:a 64k -shortest "$out"
  echo "  made $out"
}

M=/media/movies
S="/media/shows/FinFold Test Show (2020) [tvdbid-999001]"

echo "Making sample media in ./data/media"
make "$M/Big Buck Bunny (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].mkv" 1920 1080 0
make "$M/Big Buck Bunny 720p (2008) [tmdbid-10378]/Big Buck Bunny (2008) [tmdbid-10378].mp4" 1280 720 90
if ! ls "$M"/Sintel* >/dev/null 2>&1; then
  make "$M/Sintel (2010) [tmdbid-45745]/Sintel (2010) [tmdbid-45745].mkv" 1280 720 180
fi
make "$S/Season 01/FinFold Test Show S01E01.mkv" 1920 1080 0
make "$S/Season 01/FinFold Test Show S01E02.mkv" 1920 1080 0
make "$S/Season 1/FinFold Test Show - S01E01 - 720p.mp4" 1280 720 270
echo "Sample media ready."
