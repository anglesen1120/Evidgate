#!/usr/bin/env bash
set -euo pipefail
# Downloads the pinned artefacts, checks their digests, builds the job image and the guest rootfs.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

mkdir -p "$CACHE" "$OUT"
staging=$(mktemp -d)
trap 'rm -rf "$staging"' EXIT

fetch() {
  curl -fsSL "$1" -o "$staging/$3"
  echo "$2  $staging/$3" | sha256sum -c -
}

fetch "$FIRECRACKER_URL" "$FIRECRACKER_SHA256" firecracker.tgz
tar -xzf "$staging/firecracker.tgz" -C "$staging" "$FIRECRACKER_MEMBER"
install -m 755 "$staging/$FIRECRACKER_MEMBER" "$CACHE/firecracker"
fetch "$CLOUD_HYPERVISOR_URL" "$CLOUD_HYPERVISOR_SHA256" cloud-hypervisor
install -m 755 "$staging/cloud-hypervisor" "$CACHE/cloud-hypervisor"
fetch "$KERNEL_URL" "$KERNEL_SHA256" vmlinux
install -m 644 "$staging/vmlinux" "$CACHE/vmlinux"
fetch "$GRYPE_URL" "$GRYPE_SHA256" grype.tgz
tar -xzf "$staging/grype.tgz" -C "$staging" grype
install -m 755 "$staging/grype" "$CACHE/grype"

for target in guest job rootfs; do
  docker build --quiet --label "$LABEL" --target "$target" -t "s807-$target:spike" \
    --build-arg "PLAYWRIGHT_IMAGE=$PLAYWRIGHT_IMAGE" --build-arg "NODE_IMAGE=$NODE_IMAGE" \
    -f "$HARNESS/image/Dockerfile" "$HARNESS"
done
docker run --rm --label "$LABEL" --network none s807-rootfs:spike cat /rootfs.squashfs \
  >"$CACHE/rootfs.squashfs"
chmod 644 "$CACHE/rootfs.squashfs"

"$CACHE/firecracker" --version | head -1
"$CACHE/cloud-hypervisor" --version
(cd "$CACHE" && sha256sum firecracker cloud-hypervisor vmlinux rootfs.squashfs)
ls -l "$CACHE"
