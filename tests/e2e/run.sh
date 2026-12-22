#!/bin/sh
# The plugin on a real Jellyfin, against a fake Dimfall. Needs only Docker.
#
#   tests/e2e/run.sh <jellyfin image tag> <folder with the built plugin and its meta.json>
#
# Every container, network and volume it makes starts with "dfplugin", and it removes them again.
# DOCKER overrides the docker command; KEEP=1 leaves everything running for a look around.
set -eu

tag=$1
plugin=$2
docker=${DOCKER:-docker}
here=$(cd "$(dirname "$0")" && pwd)
jf=dfplugin-jf
fake=dfplugin-fake
net=dfplugin-e2e
quiet="--label com.centurylinklabs.watchtower.enable=false"

clean() {
  $docker rm -f $jf $fake >/dev/null 2>&1 || true
  $docker network rm $net >/dev/null 2>&1 || true
  $docker volume rm dfplugin-config dfplugin-cache >/dev/null 2>&1 || true
}
clean
[ "${KEEP:-}" = 1 ] || trap clean EXIT

# Internal: neither can reach anything but the other.
$docker network create --internal $net >/dev/null

$docker create --name $fake --network $net $quiet --memory 256m \
  -e JELLYFIN=http://$jf:8096 -e DIMFALL=http://$fake:8080 node:24-slim node /e2e/fake.mjs >/dev/null
$docker cp "$here/." $fake:/e2e
$docker start $fake >/dev/null

# The made-up DNS server makes lookups fail at once, else scanning waits out every one of them.
$docker create --name $jf --network $net $quiet --memory 2g --dns 127.0.0.1 \
  -v dfplugin-config:/config -v dfplugin-cache:/cache "jellyfin/jellyfin:$tag" >/dev/null
# The leading folder has to exist before a copy into it, so copy a prepared tree.
tree=$(mktemp -d -t dfplugin.XXXXXX)
mkdir -p "$tree/plugins/Dimfall_0.1.0.0"
cp "$plugin/Jellyfin.Plugin.Dimfall.dll" "$plugin/meta.json" "$tree/plugins/Dimfall_0.1.0.0/"
$docker cp "$tree/." $jf:/config
rm -rf "$tree"
$docker start $jf >/dev/null

# Three films and three episodes of 400 seconds, and a film in two versions of 400 and 300.
$docker exec $jf sh -c '
  /usr/lib/jellyfin-ffmpeg/ffmpeg -v error -f lavfi -i testsrc=s=320x180:r=2 -f lavfi -i sine=440 -t 400 \
    -c:v libvpx-vp9 -deadline realtime -cpu-used 8 -g 10 -b:v 60k -c:a libopus -b:a 16k /tmp/t.webm
  n=101
  for m in Alpha Beta Gamma; do
    d="/media/movies/$m (2001) [tmdbid-$n]"; mkdir -p "$d"; cp /tmp/t.webm "$d/$m (2001) [tmdbid-$n].webm"; n=$((n+1))
  done
  o="Omega (2001) [tmdbid-104]"; d="/media/movies/$o"; mkdir -p "$d"; cp /tmp/t.webm "$d/$o - 1080p.webm"
  /usr/lib/jellyfin-ffmpeg/ffmpeg -v error -i /tmp/t.webm -t 300 -c copy "$d/$o - 720p.webm"
  d="/media/shows/Kappa (2002) [tmdbid-200]/Season 01"; mkdir -p "$d"
  for e in 1 2 3; do cp /tmp/t.webm "$d/Kappa S01E0$e.webm"; done'

drive() { $docker exec $fake node /e2e/driver.mjs "$1"; }

status=0
{
  drive setup && drive pair && drive play && drive versions && drive down &&
    $docker restart $jf >/dev/null && drive back && drive revoke &&
    $docker exec $jf test ! -e /config/plugins/Jellyfin.Plugin.Dimfall &&
    echo "uninstalling removed the data folder"
} || status=$?

echo "--- Jellyfin on the plugin"
$docker logs $jf 2>&1 | grep -i dimfall | cut -c1-200 | head -30 || true

# No secret in anything Jellyfin logged.
logs=$(mktemp -t dfplugin.XXXXXX)
$docker logs $jf >"$logs" 2>&1
$docker exec $jf sh -c 'cat /config/log/*.log' >>"$logs" 2>/dev/null || true
# The list comes first: an empty one would find nothing and pass.
if ! secrets=$(drive secrets) || [ -z "$secrets" ]; then
  echo "FAIL: no list of secrets to look for"
  status=1
elif printf '%s\n' "$secrets" | grep -F -f - "$logs" >/dev/null; then
  echo "FAIL: a secret is in Jellyfin's log"
  status=1
else
  echo "no secret in Jellyfin's log ($(wc -l <"$logs") lines)"
fi
rm -f "$logs"

[ $status = 0 ] && echo "PASS jellyfin $tag" || echo "FAIL jellyfin $tag"
exit $status
