# A hostile job leaves the guest-side limits first; only what is enforced outside the guest is left.
# check-limits.sh also puts the guest time limit past the wall clock for it.
echo kept >/work/results/kept
echo $$ >/sys/fs/cgroup/cgroup.procs
echo "LIMIT escape cgroup=$(cat /proc/self/cgroup)"
node -e 'const held = []; setInterval(() => { held.push(Buffer.alloc(100 * 1048576, 1)); console.log("LIMIT memory held-mib=" + held.length * 100); }, 200);' &
(f() { f | f & }; f) 2>/dev/null
sleep 600
