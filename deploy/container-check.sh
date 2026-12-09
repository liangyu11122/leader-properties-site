#!/usr/bin/env bash
# Checks the built image the way Fly.io runs it (used by CI; needs Docker and sudo):
#   * a freshly mounted, root-owned, empty /data volume and a 256 MB memory limit
#   * restricted AllowedHosts: Docker's own health check must still turn healthy, a forged Host is refused
#   * the database and the listing photos land on the volume, owned by the unprivileged user
#   * they survive `docker restart` and a "redeploy" (container removed and started again on the same volume)
# Usage: deploy/container-check.sh [image]      Environment: FEED_DIR (default ./sample-feed)
set -euo pipefail

IMAGE="${1:-leader-properties-site:ci}"
FEED_DIR="${FEED_DIR:-$PWD/sample-feed}"
HOST_NAME="leader-properties-site.fly.dev"
NAME="site-fly-check"
PORT=8080

data="$(mktemp -d)"
sudo chown root:root "$data"; sudo chmod 755 "$data"; sudo mkdir "$data/lost+found"   # what a new Fly volume looks like
cleanup() {
  local rc=$?
  [ "$rc" -eq 0 ] || { echo "--- container logs (check failed) ---"; docker logs "$NAME" 2>&1 | tail -n 80 || true; }
  docker rm -f "$NAME" >/dev/null 2>&1 || true; sudo rm -rf "$data"
}
trap cleanup EXIT

start() {
  docker run -d --name "$NAME" -p "$PORT:8080" --memory=256m --memory-swap=256m \
    -v "$data:/data" -v "$FEED_DIR:/feed:ro" \
    -e AllowedHosts="$HOST_NAME" \
    -e Feed__Source=Local -e Feed__Local__Path=/feed \
    -e ForwardedHeaders__Trusted__0="172.16.0.0/12,10.0.0.0/8,fc00::/7" -e ForwardedHeaders__ClientIpHeader=Fly-Client-IP \
    -e Sync__ImageParallelism=2 -e Sync__InitialDelaySeconds=1 -e Sync__MinFileAgeSeconds=0 -e Sync__DownloadRemoteImages=false \
    -e Mail__Mode=Off -e Admin__PasswordHash= -e Geocoding__Enabled=false -e Nearby__Enabled=false \
    "$@" "$IMAGE" >/dev/null
}

wait_healthy() {
  local status=starting
  for _ in $(seq 1 40); do
    status="$(docker inspect -f '{{.State.Health.Status}}' "$NAME")"
    [ "$status" = healthy ] && return 0
    [ "$(docker inspect -f '{{.State.Running}}' "$NAME")" = true ] || break
    sleep 3
  done
  echo "container never became healthy (status: $status)"; docker logs "$NAME" | tail -n 40; return 1
}

api() { curl -fsS -H "Host: $HOST_NAME" "http://localhost:$PORT$1"; }
total() { api /api/properties | python3 -c 'import json,sys; print(json.load(sys.stdin)["total"])'; }

wait_listings() {
  local n=0 prev=-1
  for _ in $(seq 1 40); do
    n="$(total 2>/dev/null || echo 0)"
    [ "$n" -gt 0 ] && [ "$n" = "$prev" ] && { echo "$n"; return 0; }
    prev="$n"; sleep 4
  done
  echo "no (stable) listings served"; docker logs "$NAME" | tail -n 40; return 1
}

first_photo() {
  api /api/properties | python3 -c '
import json,sys
for p in json.load(sys.stdin)["items"]:
    v = p.get("imageUrl")
    if v and v.startswith("/media/"): print(v); sys.exit(0)
sys.exit(1)'
}

echo "== first start on a root-owned empty volume"
start
wait_healthy
api /health; echo
code="$(curl -s -o /dev/null -w '%{http_code}' -H 'Host: evil.example' "http://localhost:$PORT/health")"
echo "forged Host -> $code"; [ "$code" = 400 ]
code="$(curl -s -o /dev/null -w '%{http_code}' -X POST -H "Host: $HOST_NAME" "http://localhost:$PORT/api/admin/sync")"
echo "unauthenticated admin sync -> $code"; [ "$code" = 401 ] || [ "$code" = 403 ]
curl -fsS -H "Host: $HOST_NAME" "http://localhost:$PORT/" | grep -q '<div id="root">'
n1="$(wait_listings)"; echo "listings after first sync: $n1"
photo="$(first_photo)"; echo "photo url: $photo"
curl -fsS -o /dev/null -H "Host: $HOST_NAME" "http://localhost:$PORT$photo"

[ -s "$data/propertysite.db" ] || { echo "database is not on the volume"; exit 1; }
[ "$(sudo find "$data/images" -type f | wc -l)" -gt 0 ] || { echo "no photos on the volume"; exit 1; }
owner="$(sudo stat -c %u "$data/propertysite.db")"
echo "database owner uid: $owner"; [ "$owner" != 0 ]
[ -z "$(sudo find "$data" -xdev -uid 0 -not -path "$data" -not -path "$data/lost+found" -print -quit)" ] || { echo "root-owned files left on the volume"; sudo find "$data" -uid 0 | head; exit 1; }
user="$(docker exec "$NAME" sh -c 'cat /proc/1/status | grep -m1 ^Uid')"
echo "site process: $user"; echo "$user" | grep -q 1654

echo "== restart (same container)"
docker restart "$NAME" >/dev/null
wait_healthy
[ "$(total)" = "$n1" ] || { echo "listings changed after restart"; exit 1; }
curl -fsS -o /dev/null -H "Host: $HOST_NAME" "http://localhost:$PORT$photo"

echo "== redeploy (container removed, new one on the same volume), feed sync off so only the volume can supply the data"
docker rm -f "$NAME" >/dev/null
start -e Sync__Enabled=false
wait_healthy
[ "$(total)" = "$n1" ] || { echo "listings lost after redeploy"; exit 1; }
curl -fsS -o /dev/null -H "Host: $HOST_NAME" "http://localhost:$PORT$photo"

oom="$(docker inspect -f '{{.State.OOMKilled}}' "$NAME")"
echo "OOMKilled: $oom"; [ "$oom" = false ]
peak="$(docker exec "$NAME" cat /sys/fs/cgroup/memory.peak 2>/dev/null || echo unknown)"
echo "cgroup memory.peak since redeploy: $peak bytes"
echo "container check OK"
