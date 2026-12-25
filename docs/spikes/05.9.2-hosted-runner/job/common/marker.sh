# Markers are assembled at run time, so the job's own files never contain the searched string.
marker() { printf 'S807-%s-%s' "$1" 'c41d9a7e02'; }

# Counts the places a marker is found: every block device the guest has, then the file system.
search() {
  hits=0
  for device in /dev/vd*; do
    found=$(tr '\0' '\n' <"$device" | grep -c -F "$1" || true)
    echo "SEE search $2 $device hits=$found"
    hits=$((hits + found))
  done
  # Every file system the guest has mounted, bar the kernel's own views and the devices above.
  found=$(grep -rlsF --exclude-dir=proc --exclude-dir=sys --exclude-dir=dev "$1" / /dev/shm | wc -l)
  echo "SEE search $2 files hits=$found"
  echo "SEE total $2 hits=$((hits + found))"
}

# Writes the marker through the overlay to the scratch disk and keeps it in this shell's memory
# for the given seconds.
hold_marker() {
  marker "$1" >/work/marker
  sync
  search "$(marker "$1")" own
  echo 'SEE marker-written'
  sleep "$2"
}
