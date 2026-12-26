#!/usr/bin/env bash
set -euo pipefail
# Bytes per event and per result, per table and per index.
#
# usage: scripts/load/stack/row-size.sh snapshot <file>            size snapshot of the database
#        scripts/load/stack/row-size.sh report <before> <after>    the difference as CSV on stdout:
#   kind,name,bytes,table_bytes,index_bytes,rows_inserted,bytes_per_event,bytes_per_result,share_pct
# Take the "before" snapshot after seeding and before the burst, the "after" one once verify.sh
# passes. "result" is a case_attempt row and "event" an event row; both come from the same
# snapshots (the 'count' rows). Autovacuum can move sizes between the two snapshots, and a
# whole-table total includes every row the run wrote to it, not only the ingest path's.

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

report() {
  local before="${1:?usage: row-size.sh report <before> <after>}" after="${2:?usage: row-size.sh report <before> <after>}"
  awk -F, -v OFS=, '
    FNR == 1 { next }
    NR == FNR { for (i = 3; i <= 6; i++) base[$1 SUBSEP $2, i] = $i; next }
    {
      key = $1 SUBSEP $2
      for (i = 3; i <= 6; i++) d[key, i] = $i - base[key, i]
      kind[++n] = $1; name[n] = $2
      if ($1 == "count" && $2 == "event") events = d[key, 3]
      if ($1 == "count" && $2 == "case_attempt") results = d[key, 3]
      if ($1 == "table") total += d[key, 3]
    }
    END {
      print "kind,name,bytes,table_bytes,index_bytes,rows_inserted,bytes_per_event,bytes_per_result,share_pct"
      for (j = 1; j <= n; j++) {
        key = kind[j] SUBSEP name[j]
        if (kind[j] == "count" || d[key, 3] == 0) continue
        pe = events > 0 ? sprintf("%.1f", d[key, 3] / events) : ""
        pr = results > 0 ? sprintf("%.1f", d[key, 3] / results) : ""
        share = (kind[j] == "table" && total > 0) ? sprintf("%.1f", 100 * d[key, 3] / total) : ""
        print kind[j], name[j], d[key, 3], d[key, 4], d[key, 5], d[key, 6], pe, pr, share
      }
      printf "# events %d, results %d, whole-database table growth %d bytes\n", events, results, total
    }' "$before" "$after"
}

case "${1:-}" in
  snapshot) lg_psql -f - <"$SCRIPT_DIR/row-size.sql" >"${2:?usage: row-size.sh snapshot <file>}" ;;
  report) shift; report "$@" ;;
  *) die "usage: row-size.sh snapshot <file> | report <before> <after>" ;;
esac
