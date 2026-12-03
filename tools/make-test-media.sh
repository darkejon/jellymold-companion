#!/usr/bin/env bash
# A small library for the test servers, generated rather than copied: five films (one letterboxed, one with
# subtitles), a series of three episodes, a series chaptered every two minutes, an album of three songs and two audiobooks (one file, and one split into
# chapter files). Test patterns and tones, a few tens of megabytes in all. Written to test-media/ (gitignored).
set -euo pipefail
cd "$(dirname "$0")/.."

FFMPEG="$(command -v ffmpeg || echo /Applications/Jellyfin.app/Contents/MacOS/ffmpeg)"
OUT="test-media"

video() { # path seconds title
  mkdir -p "$(dirname "$1")"
  [[ -f "$1" ]] && return
  "$FFMPEG" -loglevel error -f lavfi -i "testsrc=size=320x180:rate=5:duration=$2" -f lavfi -i "sine=frequency=330:duration=$2" \
    -c:v libx264 -preset ultrafast -crf 40 -c:a aac -b:a 32k -metadata title="$3" -shortest "$1"
}

audio() { # path seconds title artist album track
  mkdir -p "$(dirname "$1")"
  [[ -f "$1" ]] && return
  "$FFMPEG" -loglevel error -f lavfi -i "sine=frequency=440:duration=$2" -c:a libmp3lame -b:a 32k \
    -metadata title="$3" -metadata artist="$4" -metadata album_artist="$4" -metadata album="$5" -metadata track="$6" "$1"
}

video "$OUT/Movies/Test Film (2020)/Test Film (2020).mkv" 300 "Test Film"
video "$OUT/Movies/Another Film (2021)/Another Film (2021).mkv" 240 "Another Film"
# Ten minutes: long enough that Jellyfin's ordinary resume rules apply (anything under five is ticked watched at 5%).
video "$OUT/Movies/Long Film (2019)/Long Film (2019).mkv" 600 "Long Film"
# Two embedded text subtitle tracks, for the task that prepares subtitles ahead of time.
subtitled="$OUT/Movies/Subtitled Film (2018)/Subtitled Film (2018).mkv"
if [[ ! -f "$subtitled" ]]; then
  mkdir -p "$(dirname "$subtitled")"
  srt="$(mktemp).srt"
  printf '1\n00:00:01,000 --> 00:00:04,000\nThe first line.\n\n2\n00:00:05,000 --> 00:00:08,000\nThe second line.\n' > "$srt"
  "$FFMPEG" -loglevel error -f lavfi -i "testsrc=size=320x180:rate=5:duration=120" -f lavfi -i "sine=frequency=330:duration=120" \
    -i "$srt" -i "$srt" -map 0:v -map 1:a -map 2:s -map 3:s -c:v libx264 -preset ultrafast -crf 40 -c:a aac -b:a 32k -c:s srt \
    -metadata:s:s:0 language=eng -metadata:s:s:1 language=fra -shortest "$subtitled"
  rm -f "$srt"
fi
# Letterboxed: a 2.39:1 picture stored in a 16:9 frame with the bars as black pixels, as a widescreen film is on Blu-ray,
# for measuring black bars. 46 rows of black at the top and the bottom of 640 x 360.
scope="$OUT/Movies/Scope Film (2022)/Scope Film (2022).mkv"
if [[ ! -f "$scope" ]]; then
  mkdir -p "$(dirname "$scope")"
  "$FFMPEG" -loglevel error -f lavfi -i "testsrc2=size=640x268:rate=5:duration=600" -f lavfi -i "sine=frequency=330:duration=600" \
    -vf "pad=640:360:0:46:black" -c:v libx264 -preset ultrafast -crf 40 -g 25 -c:a aac -b:a 32k -metadata title="Scope Film" -shortest "$scope"
fi
for e in 1 2 3; do
  video "$OUT/Shows/Test Show/Season 01/Test Show S01E0$e.mkv" 180 "Episode $e"
done
# Chaptered by the clock, a mark every two minutes, as Yellowjackets is every ten: a learned intro or credits on it cannot
# be right, and the plugin refuses one (0.13.0).
for e in 1 2; do
  clock="$OUT/Shows/Clock Show/Season 01/Clock Show S01E0$e.mkv"
  [[ -f "$clock" ]] && continue
  mkdir -p "$(dirname "$clock")"
  marks="$(mktemp)"
  { echo ";FFMETADATA1"; for c in 0 1 2 3 4; do
      printf '[CHAPTER]\nTIMEBASE=1/1000\nSTART=%d\nEND=%d\n' $((c * 120000)) $(((c + 1) * 120000)); done; } > "$marks"
  "$FFMPEG" -loglevel error -f lavfi -i "testsrc=size=320x180:rate=5:duration=600" -f lavfi -i "sine=frequency=330:duration=600" \
    -i "$marks" -map 0:v -map 1:a -map_chapters 2 -c:v libx264 -preset ultrafast -crf 40 -c:a aac -b:a 32k \
    -metadata title="Episode $e" -shortest "$clock"
  rm -f "$marks"
done
audio "$OUT/Music/Test Artist/Test Album/01 - First Song.mp3" 200 "First Song" "Test Artist" "Test Album" 1
audio "$OUT/Music/Test Artist/Test Album/02 - Second Song.mp3" 150 "Second Song" "Test Artist" "Test Album" 2
audio "$OUT/Music/Test Artist/Test Album/03 - Long Song.mp3" 400 "Long Song" "Test Artist" "Test Album" 3
audio "$OUT/Audiobooks/Test Author/One File Book/One File Book.mp3" 600 "One File Book" "Test Author" "One File Book" 1
for c in 1 2 3; do
  audio "$OUT/Audiobooks/Test Author/Chapter Book/Chapter $c.mp3" 240 "Chapter $c" "Test Author" "Chapter Book" "$c"
done

du -sh "$OUT"
