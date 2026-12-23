#!/bin/sh
# Installs the plugin the way people do, from a plugin repository, then updates Jellyfin itself from
# one series to the next: the right build has to follow, and Dimfall has to stay connected.
#
#   tests/e2e/install.sh [artifacts folder] [old jellyfin tag] [new jellyfin tag]
#
# Run scripts/package.sh first. Names, network and clean-up are as in run.sh.
set -eu

artifacts=${1:-artifacts}
old=${2:-10.11.11}
new=${3:-12.4}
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

$docker network create --internal $net >/dev/null
$docker create --name $fake --network $net $quiet --memory 256m \
  -e JELLYFIN=http://$jf:8096 -e DIMFALL=http://$fake:8080 -e REPOSITORY=http://$fake:8081 \
  node:24-slim node /e2e/fake.mjs >/dev/null
$docker cp "$here/." $fake:/e2e
$docker cp "$here/../../scripts/manifest.mjs" $fake:/e2e/manifest.mjs
$docker cp "$artifacts/." $fake:/artifacts
$docker start $fake >/dev/null
$docker exec -d $fake node /e2e/install.mjs repository

jellyfin() {
  $docker rm -f $jf >/dev/null 2>&1 || true
  $docker run -d --name $jf --network $net $quiet --memory 2g --dns 127.0.0.1 \
    -v dfplugin-config:/config -v dfplugin-cache:/cache "jellyfin/jellyfin:$1" >/dev/null
}
drive() { $docker exec $fake node /e2e/install.mjs "$1"; }

status=0
{
  jellyfin "$old" && drive install && $docker restart $jf >/dev/null && drive connect &&
    $docker stop $jf >/dev/null && jellyfin "$new" && drive update &&
    $docker restart $jf >/dev/null && drive connected
} || status=$?

echo "--- Jellyfin on the plugin"
$docker logs $jf 2>&1 | grep -iE "dimfall|plugin" | cut -c1-220 | tail -25 || true
[ $status = 0 ] && echo "PASS from $old to $new" || echo "FAIL from $old to $new"
exit $status
