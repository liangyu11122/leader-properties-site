#!/usr/bin/env bash
# Measures the memory the site needs on a 256 MB machine (manual: .github/workflows/memory-check.yml; needs Docker, sudo, python3 + Pillow).
#   1. generates a feed with big photos (half 24-megapixel, half 6-megapixel; one listing with 100 of them)
#   2. runs the image with a hard 256 MB limit and no swap, a root-owned volume, the settings from fly.toml
#   3. lets the first full sync (download -> decode -> resize -> encode) finish, then runs the school-data import next to the running site
# Prints the peak anonymous memory of the whole container (what Fly's RAM bills; file cache is reclaimable and ignored),
# the peak resident size of the site process itself, and whether the kernel killed anything.
# Usage: deploy/memory-check.sh [image] [image-parallelism]
set -euo pipefail
trap 'echo "FAILED rc=$? at line $LINENO: $BASH_COMMAND"' ERR
IMAGE="${1:-leader-properties-site:ci}"
PAR="${2:-2}"
NAME="site-mem-check"
PORT=8080
work="$(mktemp -d)"; feed="$work/feed"; data="$work/data"
mkdir -p "$feed" "$data"
sudo chown root:root "$data"; sudo chmod 755 "$data"
sampler_pid=""
cleanup() { [ -z "$sampler_pid" ] || kill "$sampler_pid" 2>/dev/null || true; docker rm -f "$NAME" >/dev/null 2>&1 || true; sudo rm -rf "$work"; }
trap cleanup EXIT

echo "== generating the feed"
cp sample-feed/*.xml "$feed"/
python3 - "$feed" <<'PY'
import glob, io, os, random, sys
from PIL import Image, ImageChops
out = sys.argv[1]
random.seed(7)
def photo(w, h):
    small = Image.new("RGB", (w // 40, h // 40))
    small.putdata([(random.randrange(256), random.randrange(256), random.randrange(256)) for _ in range(small.width * small.height)])
    img = small.resize((w, h), Image.BICUBIC)
    noise = Image.effect_noise((w, h), 12).convert("RGB")
    return ImageChops.add(img, noise, 1.0, -128)
bases = []
for i in range(12):
    w, h = (6000, 4000) if i % 2 == 0 else (3000, 2000)
    buf = io.BytesIO(); photo(w, h).save(buf, "JPEG", quality=85); bases.append(buf.getvalue())
names = sorted({os.path.basename(p) for p in glob.glob("sample-feed/*.jpg")})
for n, name in enumerate(names):
    data = bases[n % len(bases)] + (b"\0" * (n + 1))   # trailing padding: every file is different, JPEG ignores it
    open(os.path.join(out, name), "wb").write(data)
print(len(names), "photos,", sum(os.path.getsize(os.path.join(out, n)) for n in names) // 1048576, "MB")
PY

echo "== starting the container (256 MB, no swap, parallelism $PAR)"
docker run -d --name "$NAME" -p "$PORT:8080" --memory=256m --memory-swap=256m \
  -v "$data:/data" -v "$feed:/feed:ro" \
  -e AllowedHosts=localhost -e Feed__Source=Local -e Feed__Local__Path=/feed \
  -e Sync__ImageParallelism="$PAR" -e Sync__InitialDelaySeconds=1 -e Sync__MinFileAgeSeconds=0 -e Sync__DownloadRemoteImages=false \
  -e Mail__Mode=Off -e Admin__PasswordHash= -e Geocoding__Enabled=false -e Nearby__Enabled=false \
  ${EXTRA_DOCKER_ARGS:-} "$IMAGE" >/dev/null

cid="$(docker inspect -f '{{.Id}}' "$NAME")"
stat=""
for p in "/sys/fs/cgroup/system.slice/docker-$cid.scope/memory.stat" "/sys/fs/cgroup/docker/$cid/memory.stat"; do [ -r "$p" ] && stat="$p" && break; done
[ -n "$stat" ] || { echo "cannot find the container's cgroup"; exit 1; }
peakfile="$work/peak_anon"; echo 0 > "$peakfile"
( while true; do
    a="$(awk '$1=="anon"{print $2}' "$stat" 2>/dev/null || echo 0)"
    [ "${a:-0}" -gt "$(cat "$peakfile")" ] && echo "$a" > "$peakfile"
    sleep 0.25
  done ) &
sampler_pid=$!
mb() { echo $(( $1 / 1048576 )); }
hwm() { docker exec "$NAME" sh -c 'grep -E "^(VmHWM|VmRSS)" /proc/1/status' | tr -s ' ' | tr '\n' ' '; echo; }

echo "== waiting for the first full sync"
prev=-1
for _ in $(seq 1 120); do
  n="$(curl -fsS -H 'Host: localhost' "http://localhost:$PORT/api/properties?pageSize=1" 2>/dev/null | python3 -c 'import json,sys; print(json.load(sys.stdin)["total"])' 2>/dev/null || echo 0)"
  imgs="$( (sudo find "$data/images" -type f 2>/dev/null || true) | wc -l)"
  echo "listings=$n image-files=$imgs peak-anon=$(mb "$(cat "$peakfile")") MB"
  [ "$(docker inspect -f '{{.State.Running}}' "$NAME")" = true ] || { echo "CONTAINER DIED (OOMKilled=$(docker inspect -f '{{.State.OOMKilled}}' "$NAME"), exit=$(docker inspect -f '{{.State.ExitCode}}' "$NAME"))"; docker logs "$NAME" 2>&1 | grep -v QuerySplitting | tail -n 40; exit 1; }
  [ "$n" -gt 0 ] && [ "$imgs" = "$prev" ] && break
  prev="$imgs"; sleep 5
done
echo "sync peak anon: $(mb "$(cat "$peakfile")") MB; site process: $(hwm)"
sync_peak="$(cat "$peakfile")"
[ "$(docker inspect -f '{{.State.OOMKilled}}' "$NAME")" = false ] || { echo "OOM KILLED during the sync"; docker logs "$NAME" | tail -n 30; exit 1; }
if [ -n "${SKIP_IMPORT:-}" ]; then echo "RESULT sync_peak_anon_mb=$(mb "$sync_peak") oom_killed=false parallelism=$PAR extra=[${EXTRA_DOCKER_ARGS:-}] (school import skipped)"; exit 0; fi

echo "== school-data import next to the running site (max 20 minutes)"
set +e
timeout 1200 docker exec "$NAME" /app/docker-entrypoint.sh import-school-data 2>&1 | tail -n 5
import_rc=${PIPESTATUS[0]}
set -e
echo "import exit code: $import_rc"
sleep 2
echo "import peak anon (whole container): $(mb "$(cat "$peakfile")") MB; site process: $(hwm)"
oom="$(docker inspect -f '{{.State.OOMKilled}}' "$NAME")"
echo "RESULT sync_peak_anon_mb=$(mb "$sync_peak") total_peak_anon_mb=$(mb "$(cat "$peakfile")") oom_killed=$oom parallelism=$PAR import_exit=$import_rc"
[ "$oom" = false ]
