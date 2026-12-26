#!/usr/bin/env bash
set -euo pipefail
# Replays the golden corpus through both runners with the network cut off, then scans the corpus for
# secrets and machine identity. Needs `npm ci` and a Release build of the solution.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
SELF="$ROOT/scripts/conformance.sh"
HARNESS="src/Tools/Evidgate.GoldenHarness/bin/Release/net10.0/Evidgate.GoldenHarness.dll"
CORPUS=(fixtures/junit-pytest fixtures/playwright-reporter fixtures/evidgate-ci)
BUDGET_SECONDS=60
work=""
listener=""

die() {
  echo "conformance: $*" >&2
  exit 2
}

stop_listener() {
  [ -n "$listener" ] || return 0
  kill "$listener" 2>/dev/null || true
  wait "$listener" 2>/dev/null || true
  listener=""
}

cleanup() {
  stop_listener
  [ -z "$work" ] || rm -rf "$work"
}

# --- corpus scan -------------------------------------------------------------

# machine_names — this machine's account and host names. Generic ones identify nobody and are
# ordinary words in the corpus (`runner` is a case.json member).
machine_names() {
  local user host name
  user="$(id -un)"
  host="$(hostname)"
  for name in "$user" "$host" "${host%%.*}"; do
    case "$name" in
      runner | root | user | host | localhost | ?? | ?) ;;
      *) printf '%s\n' "$name" ;;
    esac
  done | sort -u
}

# scan_corpus <root> — 0 when clean; prints every hit as `file:line:match`.
scan_corpus() {
  local root="$1" hits name dir args=() only=()
  for dir in "${CORPUS[@]}"; do
    [ -d "$root/$dir" ] || die "corpus directory '$dir' is missing under $root"
    args+=("$dir")
    only+=(--only "$dir")
  done
  hits="$(
    cd "$root"
    grep -rnoE '/Users/[A-Za-z0-9._-]+|/home/[A-Za-z0-9._-]+|[A-Za-z]:\\Users\\' "${args[@]}" |
      grep -vE ':/home/user$' || true
    grep -rnoE 'hostname="[^"]*"' "${args[@]}" | grep -vF ':hostname="host"' || true
    while IFS= read -r name; do
      [ -z "$name" ] || grep -rniowF -e "$name" "${args[@]}" || true
    done <<<"$CONFORMANCE_NAMES"
  )"
  if [ -n "$hits" ]; then
    printf 'conformance: machine identity in the corpus:\n%s\n' "$hits" >&2
    return 1
  fi
  bash "$ROOT/scripts/check-no-secret-literals.sh" --root "$root" "${only[@]}"
}

# expect_dirty <root> <file> <text> — the scan must reject <text> planted in <file>.
expect_dirty() {
  local root="$1" file="$1/$2" planted="$3"
  cp "$file" "$work/kept"
  printf '\n%s\n' "$planted" >>"$file"
  if scan_corpus "$root" >/dev/null 2>&1; then
    die "self-test: the corpus scan accepted a planted value in $2"
  fi
  cp "$work/kept" "$file"
}

self_test() {
  local root="$work/scan" dir
  local report="fixtures/junit-pytest/ci-pytest/report.xml"
  for dir in "${CORPUS[@]}"; do
    mkdir -p "$root/$dir"
    cp -R "$ROOT/$dir/." "$root/$dir/"
  done
  scan_corpus "$root" || die "self-test: the untouched copy of the corpus is not clean"
  expect_dirty "$root" "$report" "<!-- /home/$(printf 'ali%s' ce)/work -->"
  expect_dirty "$root" "$report" "<testsuite hostname=\"build-7\"/>"
  # Built at run time so that this file holds no secret-shaped text itself.
  expect_dirty "$root" "$report" "$(printf 'ghp_%036d' 0)"
  # A name only the machine-name search can catch.
  CONFORMANCE_NAMES="$CONFORMANCE_NAMES"$'\n'probe-account-x
  expect_dirty "$root" "$report" "<!-- probe-account-x -->"
  echo "conformance: the corpus scan rejects a home path, a host name, a machine name and a token"
}

# --- network isolation -------------------------------------------------------

# Sets SANDBOX to a command prefix that runs its arguments without a network.
choose_sandbox() {
  case "$(uname -s)" in
    Darwin)
      SANDBOX=(sandbox-exec -p '(version 1)(allow default)(deny network*)(allow network* (local unix-socket))(allow network* (remote unix-socket))')
      ;;
    Linux)
      if bwrap --unshare-net --dev-bind / / true 2>/dev/null; then
        SANDBOX=(bwrap --unshare-net --dev-bind / /)
      elif unshare -rn true 2>/dev/null; then
        SANDBOX=(unshare -rn)
      elif sudo -n unshare -n true 2>/dev/null; then
        # Root only long enough to make the namespace; the run stays this user's.
        SANDBOX=(sudo -n --preserve-env unshare -n -- sudo -n --preserve-env -u "$(id -un)" -- env "PATH=$PATH" "HOME=$HOME")
      else
        die "cannot cut the network: install bubblewrap or allow unprivileged user namespaces"
      fi
      ;;
    *) die "cannot cut the network on $(uname -s)" ;;
  esac
}

# Prints `open` or `blocked`: can this process reach the listener on the host's loopback?
probe() {
  node -e '
    const socket = require("node:net").connect(Number(process.argv[1]), "127.0.0.1");
    const done = (word) => { console.log(word); process.exit(0); };
    socket.on("connect", () => done("open"));
    socket.on("error", () => done("blocked"));
    setTimeout(() => done("blocked"), 2000);
  ' "$1"
}

# The sandbox is only proof if the same probe gets through without it.
prove_isolation() {
  local port="" deadline=$((SECONDS + 10))
  node -e '
    require("node:net").createServer((socket) => socket.end())
      .listen(0, "127.0.0.1", function () { console.log(this.address().port); });
  ' >"$work/port" &
  listener=$!
  while [ -z "$port" ]; do
    [ "$SECONDS" -lt "$deadline" ] || die "the probe listener did not start"
    port="$(cat "$work/port")"
  done
  [ "$(probe "$port")" = open ] || die "the network probe fails even without the sandbox"
  [ "$("${SANDBOX[@]}" bash "$SELF" --probe "$port")" = blocked ] ||
    die "the sandbox does not cut the network"
  stop_listener
  echo "conformance: network cut off (a probe that connects outside the sandbox is blocked inside)"
}

# --- run ---------------------------------------------------------------------

# Every part runs even after a failure, so one run shows every difference.
inner() {
  local status=0
  cd "$ROOT"
  echo "conformance: .NET parsers"
  DOTNET_EnableDiagnostics=0 dotnet "$HARNESS" --fixtures fixtures --strict || status=1
  echo "conformance: Playwright adapter"
  node node_modules/vitest/vitest.mjs run packages/adapter-playwright/src/conformance.test.ts || status=1
  echo "conformance: corpus scan"
  self_test || status=1
  scan_corpus "$ROOT" || status=1
  return "$status"
}

main() {
  local status=0 started
  work="$(mktemp -d)"
  trap cleanup EXIT
  case "${1:-}" in
    --probe)
      probe "$2"
      return
      ;;
    --inner)
      inner
      return
      ;;
    "") ;;
    *) die "unknown argument '$1'" ;;
  esac
  [ -f "$ROOT/$HARNESS" ] || die "$HARNESS is missing: run scripts/verify.sh --stage restore --stage build first"
  started=$SECONDS
  # Read before the sandbox: a user namespace renames the account to root.
  CONFORMANCE_NAMES="$(machine_names)"
  export CONFORMANCE_NAMES
  choose_sandbox
  prove_isolation
  "${SANDBOX[@]}" bash "$SELF" --inner || status=1
  echo "conformance: $((SECONDS - started))s of ${BUDGET_SECONDS}s"
  [ $((SECONDS - started)) -lt "$BUDGET_SECONDS" ] || die "over the ${BUDGET_SECONDS}s budget"
  return "$status"
}

main "$@"
