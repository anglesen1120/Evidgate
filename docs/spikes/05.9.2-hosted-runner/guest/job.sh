#!/bin/sh
# Runs the job unpacked from the third disk, writes its results to the fourth and powers off.
# The "::" lines on the console are what the harness takes its times from.
set -eu
mount -t tmpfs tmpfs /tmp
mount -t tmpfs tmpfs /run
mkdir -p /dev/shm /dev/pts
mount -t tmpfs tmpfs /dev/shm
mount -t devpts devpts /dev/pts
mount -t cgroup2 cgroup2 /sys/fs/cgroup
ip link set lo up
ip -6 addr add fd00:16::2/64 dev eth0 nodad
ip -6 route add default via fd00:16::1
# An address that settles after the browser has started aborts its first page load, so the
# link-local one is replaced by one that needs no duplicate detection.
ip -6 addr flush dev eth0 scope link
ip -6 addr add fe80::2/64 dev eth0 nodad

tar -xf /dev/vdc -C /work
mkdir -p /work/results
ln -s /opt/runner/node_modules /work/node_modules
export PATH=/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin HOME=/root PLAYWRIGHT_BROWSERS_PATH=/ms-playwright

# The job's own cgroup, so that a fork bomb or a memory hog ends here and results still get out.
echo '+pids +memory' > /sys/fs/cgroup/cgroup.subtree_control
mkdir /sys/fs/cgroup/job
echo 512 > /sys/fs/cgroup/job/pids.max
echo 1700M > /sys/fs/cgroup/job/memory.max
echo 0 > /sys/fs/cgroup/job/memory.swap.max 2>/dev/null || true

limit=$(sed -n 's/.*harness\.limit=\([0-9]*\).*/\1/p' /proc/cmdline)
echo '::ready'
rc=0
sh -c 'echo $$ > /sys/fs/cgroup/job/cgroup.procs && cd /work && exec timeout -s KILL "$1" sh run.sh' job "$limit" || rc=$?
echo "::test-end rc=$rc"
echo 1 > /sys/fs/cgroup/job/cgroup.kill
tar -C /work/results -cf /dev/vdd . || echo '::results-truncated'
sync
echo '::done'
# Firecracker ends on a reset, Cloud Hypervisor on a power-off; the kernel command line says which.
if grep -q 'harness.halt=reset' /proc/cmdline; then echo b > /proc/sysrq-trigger; else echo o > /proc/sysrq-trigger; fi
sleep 30
