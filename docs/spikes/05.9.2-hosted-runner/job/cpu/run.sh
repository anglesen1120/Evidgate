echo kept >/work/results/kept
echo "LIMIT cpu vcpus=$(nproc)"
for worker in 1 2 3 4 5 6 7 8; do
  while :; do :; done &
done
wait
