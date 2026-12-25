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
echo "SEE docker-socket $(find / -xdev -name docker.sock 2>/dev/null | wc -l)"
echo "SEE kvm-device $(ls /dev/kvm 2>/dev/null | wc -l)"
echo "SEE vmx-flags $(grep -c -wE 'vmx|svm' /proc/cpuinfo || true)"
mount -t 9p host /mnt 2>/dev/null && echo 'SEE 9p mounted' || echo 'SEE 9p refused'
mount -t virtiofs host /mnt 2>/dev/null && echo 'SEE virtiofs mounted' || echo 'SEE virtiofs refused'
marker SELF >/work/marker
sync
search "$(marker SELF)" own
search "$(marker HOST)" host-canary
search "$(marker PEER)" peer
} | tee results/isolation.txt
