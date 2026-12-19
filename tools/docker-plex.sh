#!/usr/bin/env bash
# A Plex Media Server in Docker (OrbStack), for testing the Plex import (design §8.7) without a real Plex server.
# Listens on 127.0.0.1:32400 only. Its config lives in .docker/plex (gitignored); test-media/ is its library folder,
# read-only.
#
#   tools/docker-plex.sh up     create and start it. Then open http://localhost:32400/web and sign in with Plex to link
#                               it to an account: the import finds servers through the account that owns them.
#   tools/docker-plex.sh down   remove the container (its config folder stays, and with it the link to the account)
#
# Requests from this Mac and from other containers need no Plex token (ALLOWED_NETWORKS), so the test tools can set it
# up and play things on it as its owner. The port is bound to this Mac alone.
set -euo pipefail
cd "$(dirname "$0")/.."

NAME="jmc-plex"
DIR="$PWD/.docker/plex"
SERVER="http://localhost:32400"

case "${1:-}" in
  up)
    [[ -d test-media ]] || tools/make-test-media.sh
    mkdir -p "$DIR/config" "$DIR/transcode"
    docker rm -f "$NAME" >/dev/null 2>&1 || true
    docker run -d --name "$NAME" --hostname "$NAME" -p "127.0.0.1:32400:32400" \
      -e TZ="$(readlink /etc/localtime | sed 's:.*/zoneinfo/::')" \
      -e ALLOWED_NETWORKS="172.16.0.0/12,192.168.0.0/16,10.0.0.0/8" \
      -v "$DIR/config:/config" -v "$DIR/transcode:/transcode" -v "$PWD/test-media:/data:ro" \
      plexinc/pms-docker:latest >/dev/null
    for _ in $(seq 1 90); do
      [[ "$(curl -s -m 2 -o /dev/null -w '%{http_code}' "$SERVER/identity")" == "200" ]] && break
      sleep 2
    done
    echo "Plex Media Server is up on $SERVER"
    ;;
  down)
    docker rm -f "$NAME" >/dev/null
    echo "Removed $NAME (its config stays in $DIR)"
    ;;
  *)
    echo "usage: tools/docker-plex.sh up|down" >&2
    exit 2
    ;;
esac
