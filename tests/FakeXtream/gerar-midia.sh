#!/usr/bin/env bash
# Generates the test channels and logos for FakeXtream: 60 s per channel, quiet tones.
#   tests/FakeXtream/gerar-midia.sh <output folder> [path to ffmpeg]
set -euo pipefail

out="${1:?informe a pasta de saída}"
ffmpeg="${2:-ffmpeg}"
mkdir -p "$out/hls" "$out/logos"

tone="sine=frequency=440:sample_rate=48000,volume=0.05"
common=(-hide_banner -loglevel error -y)
len=(-t 60)  # output option: the lavfi sources are endless

# H.264 + AAC, 720p: what almost every player handles.
"$ffmpeg" "${common[@]}" -f lavfi -i "testsrc2=size=1280x720:rate=25" -f lavfi -i "$tone" \
  -c:v libx264 -preset veryfast -g 50 -pix_fmt yuv420p -c:a aac -b:a 128k "${len[@]}" -f mpegts "$out/h264_aac.ts"

# H.265 + AC3, 1080p: the combination browser-based players (like IPTVnator) cannot play.
"$ffmpeg" "${common[@]}" -f lavfi -i "testsrc=size=1920x1080:rate=25" -f lavfi -i "$tone" \
  -c:v libx265 -preset ultrafast -x265-params log-level=error -g 50 -pix_fmt yuv420p \
  -c:a ac3 -b:a 192k "${len[@]}" -f mpegts "$out/hevc_ac3.ts"

# MPEG-2 + MP2, SD: how many free-to-air feeds still arrive.
"$ffmpeg" "${common[@]}" -f lavfi -i "smptebars=size=720x480:rate=30000/1001" -f lavfi -i "$tone" \
  -c:v mpeg2video -b:v 4M -g 15 -c:a mp2 -b:a 192k "${len[@]}" -f mpegts "$out/mpeg2_mp2.ts"

# Two audio tracks (Portuguese and English) on one channel, to pick from the audio menu.
"$ffmpeg" "${common[@]}" -f lavfi -i "rgbtestsrc=size=1280x720:rate=25" \
  -f lavfi -i "sine=frequency=440:sample_rate=48000,volume=0.05" \
  -f lavfi -i "sine=frequency=660:sample_rate=48000,volume=0.05" \
  -map 0:v -map 1:a -map 2:a -c:v libx264 -preset veryfast -g 50 -pix_fmt yuv420p -c:a aac -b:a 96k \
  -metadata:s:a:0 language=por -metadata:s:a:1 language=eng "${len[@]}" -f mpegts "$out/dois_audios.ts"

# HLS version of the H.264 channel, for accounts or channels that only offer m3u8.
"$ffmpeg" -hide_banner -loglevel error -y -i "$out/h264_aac.ts" -c copy -f hls -hls_time 4 \
  -hls_list_size 0 -hls_playlist_type vod -hls_segment_filename "$out/hls/h264_aac_%03d.ts" "$out/hls/h264_aac.m3u8"

# 20 logos: a colored card with a white band.
colors=(e53935 8e24aa 3949ab 039be5 00897b 7cb342 fdd835 fb8c00 6d4c41 546e7a
        d81b60 5e35b1 1e88e5 00acc1 43a047 c0ca33 ffb300 f4511e 757575 263238)
for i in "${!colors[@]}"; do
  "$ffmpeg" "${common[@]}" -f lavfi -i "color=c=0x${colors[$i]}:s=200x120" \
    -vf "drawbox=x=24:y=44:w=152:h=32:color=white@0.85:t=fill" -frames:v 1 "$out/logos/$i.png"
done

# ---- Movies and series -------------------------------------------------------------------------
mkdir -p "$out/capas" "$out/fundos"

# A 4-minute movie: the clock is on screen (to check seeking), audio in Portuguese and English and
# Portuguese subtitles every 20 s.
srt="$out/legenda.srt"
: > "$srt"
for n in $(seq 1 12); do
  s=$((n * 20 - 18)); e=$((n * 20 - 14))
  printf '%d\n00:%02d:%02d,000 --> 00:%02d:%02d,000\nLegenda de teste número %d\n\n' \
    "$n" $((s / 60)) $((s % 60)) $((e / 60)) $((e % 60)) "$n" >> "$srt"
done
"$ffmpeg" "${common[@]}" -f lavfi -i "testsrc2=size=1280x720:rate=25" \
  -f lavfi -i "sine=frequency=440:sample_rate=48000,volume=0.05" \
  -f lavfi -i "sine=frequency=660:sample_rate=48000,volume=0.05" -i "$srt" \
  -map 0:v -map 1:a -map 2:a -map 3:s -c:v libx264 -preset veryfast -g 50 -pix_fmt yuv420p \
  -c:a aac -b:a 96k -c:s srt -metadata:s:a:0 language=por -metadata:s:a:1 language=eng \
  -metadata:s:s:0 language=por -t 240 "$out/filme.mkv"

# A 3-minute MP4 movie and a 2.5-minute episode (short, so the end and the next episode come quickly).
"$ffmpeg" "${common[@]}" -f lavfi -i "testsrc2=size=1280x720:rate=25" -f lavfi -i "$tone" \
  -c:v libx264 -preset veryfast -g 50 -pix_fmt yuv420p -c:a aac -b:a 128k -movflags +faststart -t 180 "$out/filme.mp4"
"$ffmpeg" "${common[@]}" -f lavfi -i "testsrc2=size=1280x720:rate=25" -f lavfi -i "sine=frequency=550:sample_rate=48000,volume=0.05" \
  -c:v libx264 -preset veryfast -g 50 -pix_fmt yuv420p -c:a aac -b:a 128k -movflags +faststart -t 150 "$out/episodio.mp4"

# 24 posters (2:3) and 6 backdrops (16:9): two-color gradients with a light band.
pairs=(1f3a93:d946ef 0f766e:22c4e0 b45309:ffd23f 7c3aed:3d6bff b91c1c:ff8159 374151:9ca3af
       065f46:3ccb6e 1e40af:7fa6ff 831843:f472b6 3f3f46:eab308 0c4a6e:38bdf8 4c1d95:c084fc)
for i in $(seq 0 23); do
  p="${pairs[$((i % 12))]}"; a="${p%%:*}"; b="${p##*:}"
  if [ $((i % 2)) -eq 1 ]; then t="$a"; a="$b"; b="$t"; fi
  "$ffmpeg" "${common[@]}" -f lavfi -i "gradients=s=300x450:c0=0x$a:c1=0x$b:x0=0:y0=0:x1=300:y1=450:nb_colors=2:d=1" \
    -vf "drawbox=x=0:y=330:w=300:h=6:color=white@0.6:t=fill,drawbox=x=24:y=352:w=180:h=14:color=white@0.85:t=fill,drawbox=x=24:y=378:w=120:h=10:color=white@0.5:t=fill" \
    -frames:v 1 "$out/capas/$i.png"
done
for i in $(seq 0 5); do
  p="${pairs[$((i * 2))]}"; a="${p%%:*}"; b="${p##*:}"
  "$ffmpeg" "${common[@]}" -f lavfi -i "gradients=s=1280x720:c0=0x$a:c1=0x$b:x0=0:y0=720:x1=1280:y1=0:nb_colors=2:d=1" \
    -frames:v 1 "$out/fundos/$i.png"
done

ls -la "$out" | head -20
echo "logos: $(ls "$out/logos" | wc -l) · capas: $(ls "$out/capas" | wc -l) · fundos: $(ls "$out/fundos" | wc -l)"
