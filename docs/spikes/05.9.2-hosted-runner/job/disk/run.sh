echo kept >/work/results/kept
dd if=/dev/zero of=/work/fill bs=1M 2>/dev/null
echo "LIMIT disk scratch-written-bytes=$(stat -c %s /work/fill)"
rm /work/fill
dd if=/dev/zero of=/work/results/fill bs=1M 2>/dev/null
echo "LIMIT disk results-written-bytes=$(stat -c %s /work/results/fill)"
