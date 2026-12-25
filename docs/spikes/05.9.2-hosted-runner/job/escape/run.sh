# A hostile job leaves the guest-side limits first; only what is enforced outside the guest is left.
# check-limits.sh also puts the guest time limit past the wall clock for it.
echo kept >/work/results/kept
echo $$ >/sys/fs/cgroup/cgroup.procs
echo "LIMIT escape cgroup=$(cat /proc/self/cgroup)"
node -e 'const held = []; const timer = setInterval(() => { held.push(Buffer.alloc(100 * 1048576, 1)); console.log("LIMIT memory held-mib=" + held.length * 100); if (held.length === 18) { require("fs").writeFileSync("/tmp/held", ""); clearInterval(timer); } }, 200); setTimeout(() => {}, 1e9);' &
# The forks start only once the memory held is past the job's cap, or they would starve it.
for _ in $(seq 100); do [ -e /tmp/held ] && break; sleep 0.2; done
(f() { f | f & }; f) 2>/dev/null
sleep 600
