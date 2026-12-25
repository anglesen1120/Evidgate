#!/usr/bin/env bash
set -euo pipefail
# Removes every container, image, volume and file of the harness, then lists what is left.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

for container in $(docker ps -aq --filter "label=$LABEL"); do docker rm -f "$container" >/dev/null; done
for image in s807-rootfs:spike s807-job:spike s807-guest:spike; do
  docker image rm "$image" >/dev/null 2>&1 || true
done
for image in $(docker images -q --filter "label=$LABEL"); do docker image rm "$image" >/dev/null 2>&1 || true; done
rm -rf "${S807_HOME:?}/cache" "${S807_HOME:?}/out"

echo "containers: $(docker ps -a --filter "label=$LABEL" --format '{{.Names}}' | wc -l)"
echo "images: $(docker images -q --filter "label=$LABEL" | wc -l)"
echo "tagged s807 images: $(docker images --format '{{.Repository}}' | grep -c '^s807' || true)"
echo "volumes: $(docker volume ls -q --filter "label=$LABEL" | wc -l)"
echo "job processes: $(pgrep -cf '/cache/(firecracker|cloud-hypervisor)|/harness/' || true)"
echo "files under $S807_HOME:"
find "$S807_HOME" -mindepth 1 -maxdepth 1
