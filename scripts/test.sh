#!/usr/bin/env bash
# End to end test: build, start Jellyfin with the plugin, set it up through its API, fake a year of
# playback, check the Wrapped API, then screenshot the page and export share cards with headless Chrome.
#
# Needs: docker, node 20+, and Chrome for playwright-core (npx playwright-core install chromium).
# Runs Jellyfin on an internal docker network with no internet access.
#
#   scripts/test.sh                       # Jellyfin 12.4
#   JF_IMAGE=jellyfin/jellyfin:10.11.11 TFM=net9.0 scripts/test.sh
#   SKIP_BUILD=1 KEEP=1 scripts/test.sh   # reuse the last build, leave the server running
#
# Results: .test/out (API answers, logs) and docs/screenshots (page and card images).
set -euo pipefail
cd "$(dirname "$0")/.."

JF_IMAGE="${JF_IMAGE:-jellyfin/jellyfin:12.4}"
TFM="${TFM:-net10.0}"
ABI="${ABI:-$([ "$TFM" = net9.0 ] && echo 10.11.0.0 || echo 12.0.0.0)}"
SHOTS="${SHOTS:-docs/screenshots}"
NAME="wrapped-test-$$"
NET="wrapped-net-$$"
UIDGID="$(id -u):$(id -g)"

log() { printf '\n== %s\n' "$*"; }

cleanup() {
  local code=$?
  if [ -n "${KEEP:-}" ]; then
    echo "KEEP set: Jellyfin left running as $NAME on network $NET"
    return
  fi
  docker logs "$NAME" > .test/out/jellyfin-console.log 2>&1 || true
  docker rm -f "$NAME" > /dev/null 2>&1 || true
  docker network rm "$NET" > /dev/null 2>&1 || true
  exit $code
}

# Fresh state. Old runs may leave files owned by the container user, so clear them from inside docker.
if [ -d .test ]; then
  docker run --rm -v "$PWD":/w alpine sh -c 'rm -rf /w/.test'
fi
mkdir -p .test/config/plugins .test/cache .test/media .test/out "$SHOTS"

if [ -z "${SKIP_BUILD:-}" ]; then
  log "build"
  bash scripts/build.sh > .test/out/build.log 2>&1 || { tail -40 .test/out/build.log; exit 1; }
  grep -E "error|warn" .test/out/build.log || true
  echo "build ok"
fi

log "install plugin ($TFM, targetAbi $ABI)"
PLUGIN_DIR=".test/config/plugins/Wrapped_1.0.0.0"
mkdir -p "$PLUGIN_DIR"
cp "artifacts/$TFM/Jellyfin.Plugin.Wrapped.dll" "$PLUGIN_DIR/"
cat > "$PLUGIN_DIR/meta.json" <<EOF
{
  "category": "General",
  "changelog": "",
  "description": "Your year on Jellyfin.",
  "guid": "129f5b55-3254-45f8-8004-ace44485df26",
  "name": "Wrapped",
  "overview": "A year in review for your Jellyfin server",
  "owner": "wrapped",
  "targetAbi": "$ABI",
  "timestamp": "2026-12-10T00:00:00.0000000Z",
  "version": "1.0.0.0",
  "status": "Active",
  "autoUpdate": false,
  "assemblies": []
}
EOF

log "test library"
[ -d node_modules/playwright-core ] || npm ci --silent
node scripts/e2e/make-media.mjs .test/media
# One clip per runtime, encoded tiny (1 fps, 128x72), then hard linked to every title that uses it.
mkdir -p .test/media/_clips
cut -f1 .test/media/clips.txt | sort -un > .test/media/_clips/runtimes.txt
docker run --rm -u "$UIDGID" -v "$PWD/.test/media":/media --entrypoint sh "$JF_IMAGE" -c '
  while read -r min; do
    /usr/lib/jellyfin-ffmpeg/ffmpeg -nostdin -loglevel error -y -f lavfi -i "color=c=0x14101f:s=128x72:r=1" \
      -t $((min * 60)) -c:v libx264 -preset ultrafast -tune stillimage -pix_fmt yuv420p "/media/_clips/$min.mkv"
  done < /media/_clips/runtimes.txt'
while IFS=$'\t' read -r min rel; do
  ln -f ".test/media/_clips/$min.mkv" ".test/media/$rel"
done < .test/media/clips.txt
mv .test/media/_clips .test/clips
echo "made $(wc -l < .test/media/clips.txt) video files from $(wc -l < .test/clips/runtimes.txt) clips"

log "start $JF_IMAGE (no internet)"
trap cleanup EXIT
docker network create --internal "$NET" > /dev/null
docker run -d --name "$NAME" --network "$NET" -u "$UIDGID" \
  -v "$PWD/.test/config":/config -v "$PWD/.test/cache":/cache -v "$PWD/.test/media":/media:ro \
  "$JF_IMAGE" > /dev/null
IP="$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$NAME")"
BASE="http://$IP:8096"
echo "Jellyfin at $BASE"

log "setup and seed"
node scripts/e2e/seed.mjs "$BASE" .test/out

log "plugin loaded"
grep -hE "Loaded plugin: .?Wrapped|Wrapped" .test/config/log/*.log | head -5 || true

log "screenshots"
node scripts/e2e/screenshot.mjs .test/out/session.json "$SHOTS"

log "done"
ls -la "$SHOTS"
