# Three targets: "guest" is the userland a job boots, "rootfs" packs it into a read-only squashfs,
# "job" is the per-job container that holds the VMM, the guest's network and the filter.
ARG PLAYWRIGHT_IMAGE
ARG NODE_IMAGE

FROM ${PLAYWRIGHT_IMAGE} AS guest
# iproute2 gives the guest its IPv6 address. Only Chromium is kept.
RUN apt-get update && apt-get install -y --no-install-recommends iproute2 && rm -rf /var/lib/apt/lists/*
RUN rm -rf /ms-playwright/firefox-* /ms-playwright/webkit-*
COPY image/package.json image/package-lock.json /opt/runner/
RUN cd /opt/runner && npm ci --omit=dev --ignore-scripts --no-audit --no-fund
COPY guest/init.sh guest/job.sh /opt/runner/
RUN chmod 755 /opt/runner/init.sh /opt/runner/job.sh && mkdir -p /mnt/scratch /mnt/root /work

FROM ${NODE_IMAGE} AS job
RUN apt-get update && apt-get install -y --no-install-recommends nftables iproute2 e2fsprogs openssl squashfs-tools && rm -rf /var/lib/apt/lists/*

FROM job AS rootfs
COPY --from=guest / /rootfs
RUN mksquashfs /rootfs /rootfs.squashfs -comp zstd -noappend -no-progress >/dev/null
