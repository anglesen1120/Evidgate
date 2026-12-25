#!/bin/sh
# Process 1 of the guest: put a per-job writable layer (second disk) over the read-only root,
# then continue inside it.
set -eu
mount -n -t proc proc /proc
mount -n -t sysfs sysfs /sys
mountpoint -q /dev || mount -n -t devtmpfs devtmpfs /dev
mount -n -t ext4 /dev/vdb /mnt/scratch
mkdir -p /mnt/scratch/upper /mnt/scratch/work
mount -n -t overlay overlay -o lowerdir=/,upperdir=/mnt/scratch/upper,workdir=/mnt/scratch/work /mnt/root
mount -n --move /proc /mnt/root/proc
mount -n --move /sys /mnt/root/sys
mount -n --move /dev /mnt/root/dev
exec chroot /mnt/root /opt/runner/job.sh
