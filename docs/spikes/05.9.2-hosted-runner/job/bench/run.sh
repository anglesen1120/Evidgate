# A fixed amount of CPU work on both vCPUs, then the two-test file.
start=$(date +%s%3N)
for worker in 1 2; do
  node -e 'let x = 0; for (let i = 0; i < 4e9; i++) x = (x + i) | 0; process.exit(x === 0.5 ? 1 : 0)' &
done
wait
echo "LIMIT bench cpu-ms=$(($(date +%s%3N) - start))"
start=$(date +%s%3N)
./node_modules/.bin/playwright test -c playwright.config.mjs
echo "LIMIT bench playwright-ms=$(($(date +%s%3N) - start))"
