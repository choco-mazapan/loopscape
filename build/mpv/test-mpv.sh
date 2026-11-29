#!/usr/bin/env bash
# Checks that an mpv.exe can do everything Loopscape asks of it, by running it under Wine with the same options and
# filters that wallpaper/Loopscape/Mpv.cs uses. Wine has no GPU video decoding, so every video here is decoded on the
# CPU; decoding on a graphics chip has to be checked on a Windows PC.
#
# Usage: test-mpv.sh <mpv.exe> <work dir>
# Needs: wine (64-bit), Xvfb (unless DISPLAY is set), ffmpeg with libx264, libx265 and libsvtav1 (to make the test
# videos), mingw-w64 (to build ipc.exe).
# Prints one line per check and exits with 1 if any failed. mpv's logs are in <work dir>/logs.
set -uo pipefail

MPV=$(realpath "${1:?usage: test-mpv.sh <mpv.exe> <work dir>}")
W=$(realpath -m "${2:?usage: test-mpv.sh <mpv.exe> <work dir>}")
HERE=$(dirname "$(realpath "$0")")
mkdir -p "$W/logs"
cd "$W"

export WINEPREFIX=$W/wine WINEDEBUG=-all
# Wine stops at startup with "free(): invalid pointer" when it has no runtime directory
export XDG_RUNTIME_DIR=$W/xdg
mkdir -p "$XDG_RUNTIME_DIR" && chmod 700 "$XDG_RUNTIME_DIR"
if [ -z "${DISPLAY:-}" ]; then
  Xvfb :99 -screen 0 1920x1080x24 >/dev/null 2>&1 &
  XVFB=$!
  trap 'kill $XVFB 2>/dev/null' EXIT
  export DISPLAY=:99
  sleep 2
fi

echo "== setting up"
cp "$MPV" mpv.exe
x86_64-w64-mingw32-gcc -O2 -o ipc.exe "$HERE/ipc.c" || exit 1
wineboot -i >/dev/null 2>&1
# Test media: a 4-second 1080p video in each format Loopscape plays, and the Windows wallpaper that the fade-in
# starts from. Loopscape copies the wallpaper to static.jpg whatever its real format is, so these are all named .jpg.
media() { [ -f "$1" ] || ffmpeg -nostdin -hide_banner -loglevel error -y "${@:2}" "$1" || exit 1; }
SRC=(-f lavfi -i testsrc2=s=1920x1080:r=30:d=4 -pix_fmt yuv420p)
media clip.h264.mp4 "${SRC[@]}" -c:v libx264 -preset veryfast
media clip.hevc.mp4 "${SRC[@]}" -c:v libx265 -preset veryfast -tag:v hvc1 -x265-params log-level=error
SVT_LOG=1 media clip.av1.mp4  "${SRC[@]}" -c:v libsvtav1 -preset 10
media static-jpeg.jpg -f lavfi -i "smptehdbars=s=2560x1440" -frames:v 1
media static-png.jpg  -f lavfi -i "smptehdbars=s=2560x1440" -frames:v 1 -c:v png -f image2
media static-bmp.jpg  -f lavfi -i "smptehdbars=s=1920x1200" -frames:v 1 -c:v bmp -f image2

# The options Mpv.Start passes (except --wid, --really-quiet and the pipe), and the blend graph of Mpv.BlendGraph
BASE=(--no-config --loop-file=no --no-audio --no-osc --no-input-default-bindings --input-cursor=no --hwdec=auto-safe
      --panscan=1.0 --idle=no --media-controls=no)
graph() {  # graph <source> <extra source filters> <opacity>
  local fill="scale=1280:720:force_original_aspect_ratio=increase,crop=1280:720"
  echo "@xfdl:format=fmt=yuv420p,@xf:lavfi=[$1,$fill$2,format=yuv420p[s];[in]$fill,format=yuv420p[v];[s][v]blend=all_mode=normal:all_opacity=$3:shortest=0:repeatlast=1[out]]"
}
FADE_EXTRA=",scale=out_color_matrix=bt709:out_range=tv"

FAILED=0
# check <name> <log> <how mpv should exit> [text the log must contain]
check() {
  local name=$1 log=$2 exit_reason=$3 want=${4:-} why=
  grep -q "Exiting\.\.\. ($exit_reason)" "$log" || why="did not exit with '$exit_reason'"
  [ -n "$want" ] && ! grep -qF -- "$want" "$log" && why="log has no '$want'"
  # These mean a feature Loopscape uses is missing or broken in this build. Wine's own complaints about GPU
  # decoding and swap chains are expected and not checked.
  local bad
  bad=$(grep -E "has failed|Impossible to convert|option not found|compiled without|\]\[f\]\[" "$log" | head -3)
  [ -n "$bad" ] && why="$bad"
  if [ -z "$why" ]; then echo "ok    $name"; else echo "FAIL  $name: $why"; FAILED=1; fi
}
play() {  # play <name> <mpv args...>
  local name=$1; shift
  timeout 120 wine mpv.exe --log-file="logs/$name.log" "$@" >/dev/null 2>&1
}

echo "== decoding"
for f in h264 hevc av1; do
  play "decode-$f" "${BASE[@]}" --vo=null --frames=60 "clip.$f.mp4"
  check "decode $f" "logs/decode-$f.log" "End of file" "VO: [null]"
done

echo "== fade-in from the wallpaper"
for s in jpeg png bmp; do
  play "fade-$s" "${BASE[@]}" --vo=null --frames=60 "--vf=$(graph "movie=static-$s.jpg" "$FADE_EXTRA" 0.5)" clip.hevc.mp4
  check "fade-in from a $s wallpaper" "logs/fade-$s.log" "End of file"
done

echo "== crossfade"
play crossfade "${BASE[@]}" --vo=null --frames=60 \
  "--vf=$(graph "movie=clip.h264.mp4:seek_point=1.5,setpts=PTS-STARTPTS" "" 0.5)" clip.av1.mp4
check "crossfade between two videos" logs/crossfade.log "End of file"

echo "== video output (d3d11 through Wine)"
play render "${BASE[@]}" --frames=30 --geometry=640x360+0+0 --no-border clip.h264.mp4
check "gpu-next on d3d11" logs/render.log "End of file" "VO: [gpu-next]"

echo "== IPC commands Loopscape sends"
# The fade-in filter at start, its opacity ramp and removal; then a crossfade the way Mpv.SwitchTo starts it,
# with the per-file options of a pixel-art style.
xfade=$(graph "movie=clip.hevc.mp4:seek_point=1.25,setpts=PTS-STARTPTS" "" 1)
cat > ipc-script.txt <<EOF
sleep 1500
{"command":["get_property","vf"]}
{"command":["vf-command","xf","all_opacity","0.4","blend"]}
{"command":["vf","remove","@xf,@xfdl"]}
{"command":["get_property","vf"]}
{"command":["loadfile","clip.av1.mp4","replace",-1,"scale=nearest,vf=%${#xfade}%$xfade"]}
sleep 1500
{"command":["get_property","scale"]}
{"command":["vf-command","xf","all_opacity","0.5","blend"]}
{"command":["get_property","vf"]}
{"command":["vf","remove","@xf,@xfdl"]}
{"command":["get_property","vf"]}
{"command":["set_property","pause",true]}
{"command":["get_property","pause"]}
{"command":["quit"]}
EOF
timeout 120 wine mpv.exe --log-file=logs/ipc.log "${BASE[@]}" --loop-file=inf --vo=null \
  "--vf=$(graph "movie=static-png.jpg" "$FADE_EXTRA" 1)" '--input-ipc-server=\\.\pipe\loopscape-test' clip.hevc.mp4 \
  >/dev/null 2>&1 &
MPV_PID=$!
timeout 60 wine ipc.exe loopscape-test ipc-script.txt > logs/ipc-replies.txt 2>/dev/null
wait $MPV_PID
check "mpv over IPC" logs/ipc.log "Quit"
r=logs/ipc-replies.txt
ipc_check() {  # ipc_check <what> <test>
  if eval "$2"; then echo "ok    IPC: $1"; else echo "FAIL  IPC: $1 (see $W/$r)"; FAILED=1; fi
}
ipc_check "both blend filters are added" '[ "$(grep -c "\"label\":\"xfdl\".*\"label\":\"xf\"" $r)" -eq 2 ]'
ipc_check "vf remove leaves no filter" '[ "$(grep -c "\"data\":\[\]" $r)" -eq 2 ]'
ipc_check "loadfile accepts the per-file options" 'grep -q "\"data\":\"nearest\"" $r'
ipc_check "pause works" 'grep -q "\"data\":true" $r'
ipc_check "no command failed" '! grep -E "\"error\":\"[^s]" $r'

exit $FAILED
