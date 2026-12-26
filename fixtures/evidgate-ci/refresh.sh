#!/usr/bin/env bash
set -euo pipefail
# Rebuilds the recorded inputs of fixtures/junit-pytest/ci-* from real runs of this repository.
# Needs uv and the .NET SDK; pass --xunit-report <file> to reuse a report produced elsewhere.

HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
ROOT=$(cd "$HERE/../.." && pwd)
XUNIT_CLASS=Canonicalization.UnitTests.GoldenVectorTests
PYTEST_VERSION=9.2.0
PYTHON_VERSION=3.13

xunit_report=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --xunit-report)
      [ "$#" -ge 2 ] || { echo "refresh: --xunit-report needs a file" >&2; exit 2; }
      xunit_report="$2"
      shift 2
      ;;
    *) echo "refresh: unknown argument '$1'" >&2; exit 2 ;;
  esac
done

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

run_pytest() { # <test file> <report>
  local status=0
  (cd "$HERE/pytest" && PYTHONDONTWRITEBYTECODE=1 uv run --quiet --no-project \
    --python "$PYTHON_VERSION" --with "pytest==$PYTEST_VERSION" \
    python -m pytest -q -p no:cacheprovider --rootdir=. \
    -o disable_test_id_escaping_and_forfeit_all_rights_to_community_support=true \
    --junitxml="$2" "$1") >"$work/pytest.log" 2>&1 || status=$?
  # 1 means a test failed, which the ledger file does on purpose.
  if [ "$status" -gt 1 ] || [ ! -s "$2" ]; then
    cat "$work/pytest.log" >&2
    exit 1
  fi
}

run_pytest test_ledger.py "$work/pytest.xml"
run_pytest test_unicode.py "$work/unicode.xml"

if [ -z "$xunit_report" ]; then
  xunit_report="$work/xunit.xml"
  DOTNET_SYSTEM_NET_DISABLEIPV6=1 dotnet run --project "$ROOT/tests/Canonicalization.UnitTests" \
    -c Release -- -class "$XUNIT_CLASS" -result-junit "$xunit_report"
fi

python3 "$HERE/build_cases.py" --pytest "$work/pytest.xml" --unicode "$work/unicode.xml" \
  --xunit "$xunit_report" --out "$ROOT/fixtures/junit-pytest" --root "$ROOT" --home "$HOME"
echo "refresh: rebuilt fixtures/junit-pytest/ci-*; expected.json files are hand-written, review the diff"
