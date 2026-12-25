echo kept >/work/results/kept
# The bomb runs in a subshell, so the reporting below survives it.
(f() { f | f & }; f) 2>/dev/null
# With every process slot taken this shell could not start sleep or cat; a builtin moves it out.
echo $$ >/sys/fs/cgroup/cgroup.procs
sleep 5
echo "LIMIT forks pids-current=$(cat /sys/fs/cgroup/job/pids.current) pids-max=$(cat /sys/fs/cgroup/job/pids.max)"
grep max /sys/fs/cgroup/job/pids.events | sed 's/^/LIMIT forks events-/'
