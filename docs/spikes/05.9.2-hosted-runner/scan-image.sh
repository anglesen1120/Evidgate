#!/usr/bin/env bash
set -euo pipefail
# Acceptance 6: size, digest, packages and licences of the guest image, and the scanners' findings.
# The repository scans npm with `npm audit` (scripts/audit-deps.sh); it has no image scanner yet,
# so the operating-system packages are scanned with a pinned Grype.
# shellcheck source=lib.sh
. "$(dirname "$0")/lib.sh"

mkdir -p "$OUT/image"
echo "rootfs bytes: $(stat -c %s "$CACHE/rootfs.squashfs")"
echo "rootfs sha256: $(sha256sum "$CACHE/rootfs.squashfs" | cut -d' ' -f1)"

guest() { docker run --rm --label "$LABEL" --network none s807-guest:spike "$@"; }

# Debian copyright files name licences in "License:" lines; the others are free text.
# shellcheck disable=SC2016
guest sh -c 'dpkg-query -W -f "\${binary:Package}\t\${Version}\n" | while IFS="	" read -r package version; do
  file="/usr/share/doc/${package%%:*}/copyright"
  licences=$(sed -n "s/^License:[[:space:]]*\(..*\)/\1/p" "$file" 2>/dev/null | sort -u | paste -sd "," -)
  printf "%s\t%s\t%s\n" "$package" "$version" "${licences:-see $file}"
done' >"$OUT/image/dpkg.tsv"
# shellcheck disable=SC2016
guest node -e 'const fs = require("node:fs"); const root = "/opt/runner/node_modules/";
  const names = fs.readdirSync(root).flatMap((n) => n.startsWith("@") ? fs.readdirSync(root + n).map((s) => `${n}/${s}`) : [n]);
  for (const name of names.filter((n) => fs.existsSync(`${root}${n}/package.json`))) {
    const p = require(`${root}${name}/package.json`); console.log(`${name}\t${p.version}\t${p.license}`); }' \
  >"$OUT/image/npm.tsv"
guest sh -c 'ls /ms-playwright; command -v node; node --version' | tee "$OUT/image/browsers.txt"
echo "dpkg packages: $(wc -l <"$OUT/image/dpkg.tsv"), npm packages: $(wc -l <"$OUT/image/npm.tsv")"
echo '--- npm packages'
cat "$OUT/image/npm.tsv"

echo '--- npm audit (production packages of the runner)'
docker run --rm --label "$LABEL" -w /opt/runner s807-guest:spike npm audit --omit=dev 2>&1 | tail -5 || true

echo '--- grype on the image'
# The image unpacks to several GiB; the host's /tmp has a quota.
export TMPDIR="$OUT/image/tmp"
mkdir -p "$TMPDIR"
docker save s807-guest:spike -o "$OUT/image/guest.tar"
GRYPE_DB_CACHE_DIR="$OUT/image/db" "$CACHE/grype" "docker-archive:$OUT/image/guest.tar" -o json \
  >"$OUT/image/grype.json"
rm -rf "$OUT/image/guest.tar" "${TMPDIR:?}"/*
"$CACHE/grype" version | grep -E '^Version'
GRYPE_DB_CACHE_DIR="$OUT/image/db" "$CACHE/grype" db status | grep -E 'Built|Schema'
jq -r '"critical findings: \([.matches[] | select(.vulnerability.severity == "Critical")] | length)"' "$OUT/image/grype.json"
jq -r '.matches | group_by(.vulnerability.severity) | .[] | "\(.[0].vulnerability.severity): \(length)"' "$OUT/image/grype.json"
echo '--- high and critical, one line per package and identifier'
jq -r '.matches[] | select(.vulnerability.severity == "High" or .vulnerability.severity == "Critical")
  | [.vulnerability.severity, .artifact.name, .artifact.version, .vulnerability.id,
     (.vulnerability.fix.state // "unknown"), (.vulnerability.fix.versions | join(",")),
     (.artifact.locations[0].path // "-")] | @tsv' \
  "$OUT/image/grype.json" | sort -u | tee "$OUT/image/high-critical.tsv"
echo "high and critical: $(wc -l <"$OUT/image/high-critical.tsv")"
