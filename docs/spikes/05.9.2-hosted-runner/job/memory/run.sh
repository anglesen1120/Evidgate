echo kept >/work/results/kept
echo "LIMIT memory guest-total-kib=$(awk '/^MemTotal:/ { print $2 }' /proc/meminfo)"
node -e 'const held = []; for (;;) { held.push(Buffer.alloc(100 * 1048576, 1)); console.log("LIMIT memory held-mib=" + held.length * 100); }'
echo "LIMIT memory process-ended rc=$?"
grep oom_kill /sys/fs/cgroup/job/memory.events | sed 's/^/LIMIT memory /'
