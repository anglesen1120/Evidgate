#!/usr/bin/env bash
# check-no-secret-values.sh — no migrated column named like a secret without a stated kind.
#
# The resulting column set of migrations/*.sql is matched, column by column and exactly, against
# scripts/secret-columns-allow.txt. The self-test runs first and proves the lint still rejects.
#
# Exit: 0 clean, non-zero on a finding or a failed self-test.
set -euo pipefail

cd "$(dirname "$0")/.."
python3 scripts/secret_columns_lint.py --self-test
python3 scripts/secret_columns_lint.py
