#!/usr/bin/env bash
set -euo pipefail
# Every artefact the harness downloads, with the digest it must match. Nothing here is committed.

export LABEL='evidgate.spike=s807'

# Guest userland: the image of the Playwright version the repository pins (1.66.1). Apache-2.0
# (Playwright); the image's Ubuntu and browser packages carry their own licences (scan-image.sh).
export PLAYWRIGHT_IMAGE='mcr.microsoft.com/playwright@sha256:6e51ecafc37cbc4a35e851b5610767561f89e7f0de7d2e91032b74a24f854199'
# Job container and rootfs builder: the Node pin of infra/review/Dockerfile.web.
export NODE_IMAGE='node:26.13.0-bookworm-slim@sha256:bc0a2afd3b74ce12222fc8bab99271e66257f021078f5f4a5d687a77d280c1d9'

# Firecracker, Apache-2.0: https://github.com/firecracker-microvm/firecracker/blob/v1.19.0/LICENSE
export FIRECRACKER_URL='https://github.com/firecracker-microvm/firecracker/releases/download/v1.19.0/firecracker-v1.19.0-x86_64.tgz'
export FIRECRACKER_SHA256='400ed33374acad0ab938d0462bfcc4b86a972ea0ae36c8caaab2cf9dc9df5d4a'
export FIRECRACKER_MEMBER='release-v1.19.0-x86_64/firecracker-v1.19.0-x86_64'

# Cloud Hypervisor, Apache-2.0 AND BSD-3-Clause:
# https://github.com/cloud-hypervisor/cloud-hypervisor/tree/v55.0/LICENSES
export CLOUD_HYPERVISOR_URL='https://github.com/cloud-hypervisor/cloud-hypervisor/releases/download/v55.0/cloud-hypervisor-static'
export CLOUD_HYPERVISOR_SHA256='ce7133bf535ed5a4e2a63ea1f26025445a5b1241f73ddfb81ff2fbcb2e803a59'

# Guest kernel, GPL-2.0: a build the Firecracker project publishes for its own CI; the same
# binary boots under both VMMs. No checksum is published for it; the digest was taken at download.
export KERNEL_URL='https://s3.amazonaws.com/spec.ccfc.min/firecracker-ci/20261216-389b9d58e0cc-0/x86_64/vmlinux-6.18.65'
export KERNEL_SHA256='7f8ba4d0787cdd4167530c686a041943b999afc1157eaf558240541a679f1030'

# Vulnerability scanner for the OS packages, Apache-2.0: https://github.com/anchore/grype
export GRYPE_URL='https://github.com/anchore/grype/releases/download/v0.124.0/grype_0.124.0_linux_amd64.tar.gz'
export GRYPE_SHA256='eac3d7bfde660dcf286c32da3e470e1dd957fe5fe31bf4b32967587b35fb28fe'
