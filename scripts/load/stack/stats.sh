#!/usr/bin/env bash
set -euo pipefail
# pg_stat_statements and PostgreSQL statistics around one measurement.
#
# usage: scripts/load/stack/stats.sh reset            before the burst: clears pg_stat_statements
#                                                      the database, WAL, I/O and checkpointer counters
#        scripts/load/stack/stats.sh dump <out-dir>   after drain: writes statements.csv,
#                                                      classes.csv, audit_per_org.csv, database.csv,
#                                                      wal.csv, checkpointer.csv, io.csv
# Do not reset between the burst and its dump. Reset clears counters only; no setting changes.

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

SECTION_FILE="$SCRIPT_DIR/stats-dump.sql"

dump() {
  local out="${1:?usage: stats.sh dump <out-dir>}" name
  mkdir -p "$out"
  while read -r name; do
    awk -v want="$name" '/^-- @@ /{on = ($3 == want); next} on' "$SECTION_FILE" \
      | lg_psql >"$out/$name.csv"
    info "wrote $out/$name.csv ($(($(wc -l <"$out/$name.csv") - 1)) rows)"
  done < <(sed -n 's/^-- @@ //p' "$SECTION_FILE")
}

case "${1:-}" in
  reset)
    lg_psql -At -c "select pgss.pg_stat_statements_reset()" -c "select pg_stat_reset()" \
      -c "select pg_stat_reset_shared('wal')" -c "select pg_stat_reset_shared('io')" \
      -c "select pg_stat_reset_shared('checkpointer')" >/dev/null
    info "pg_stat_statements and database statistics reset at $(date -u +%Y-%m-%dT%H:%M:%SZ)"
    ;;
  dump) shift; dump "$@" ;;
  *) die "usage: stats.sh reset | dump <out-dir>" ;;
esac
