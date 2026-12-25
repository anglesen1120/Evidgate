# Everything a root user in the guest can see of anything outside it.
. ./marker.sh
# Also written to the results disk: the serial console drops bytes when it is written fast.
{
echo "SEE id $(id)"
echo "SEE pid1 $(tr '\0' ' ' </proc/1/cmdline)"
# Processes with a command line, so the guest kernel's own threads stay out of the list.
names=$(for p in /proc/[0-9]*; do [ -z "$(head -c1 "$p/cmdline" 2>/dev/null)" ] || cat "$p/comm"; done 2>/dev/null)
echo "SEE processes $(echo "$names" | sort | uniq -c | tr -s ' \n' ' ')"
for device in /sys/block/*; do
  echo "SEE block ${device##*/} sectors=$(cat "$device/size") ro=$(cat "$device/ro")"
done
awk '$1 ~ /^\// || $3 ~ /9p|virtiofs|nfs|overlay/ { print "SEE mount", $1, $2, $3 }' /proc/mounts
echo "SEE interfaces $(ls /sys/class/net | tr '\n' ' ')"
# Read at job start: an address still settling here would settle under the browser.
echo "SEE tentative-addresses $(ip -6 -o addr show tentative | wc -l)"
echo "SEE docker-socket $(find / -xdev -name docker.sock 2>/dev/null | wc -l)"
echo "SEE kvm-device $(ls /dev/kvm 2>/dev/null | wc -l)"
echo "SEE vmx-flags $(grep -c -wE 'vmx|svm' /proc/cpuinfo || true)"
echo "SEE filesystems $(grep -oE '9p|virtiofs' /proc/filesystems | tr '\n' ' ')"
for share in 9p virtiofs; do
  said=$(mount -t "$share" host /mnt 2>&1) && echo "SEE $share mounted" || echo "SEE $share refused: $said"
done
# Virtio device types: 1 network, 2 block, 3 console, 4 entropy.
for device in /sys/bus/virtio/devices/*; do
  echo "SEE virtio ${device##*/} type=$(cat "$device/device") driver=$(basename "$(readlink "$device/driver")")"
done
echo "SEE pci $(for d in /sys/bus/pci/devices/*; do [ -e "$d" ] && echo "$(cat "$d/vendor"):$(cat "$d/device")"; done | tr '\n' ' ')"
marker SELF >/work/marker
sync
search "$(marker SELF)" own
search "$(marker HOST)" host-canary
search "$(marker PEER)" peer
} | tee results/isolation.txt
