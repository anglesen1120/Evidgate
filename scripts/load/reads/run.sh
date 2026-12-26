#!/usr/bin/env bash
set -euo pipefail
# Measures the carried read and queue statements on a scratch database next to the dev one, never on the dev database.
# Each sql/NN-*.sql file seeds its own data and names its measurements; its header gives source, size and verdict rule.
#
# usage: scripts/load/reads/run.sh up            create and migrate the scratch database (scripts/dev/db-init.sh)
#        scripts/load/reads/run.sh run [NN ...]  check the statements, then seed and measure (all rows by default)
#        scripts/load/reads/run.sh down          drop the scratch database
#
# `up` needs the seven EVIDGATE_*_PASSWORD variables of db-init.sh. db-init.sh ALTERs the cluster-wide role passwords,
# so export the SAME values the running dev stack uses, or that stack loses its database logins.
# `run` and `down` need no password inside the container. Statements run under `set role`, so row security applies.
#
# optional: EVIDGATE_DB_CONTAINER [evidgate-dev-postgres; empty = host psql with EVIDGATE_DB_HOST/PORT]
#           EVIDGATE_READS_DB [evidgate_reads_scratch]   EVIDGATE_READS_OUT [/tmp/evidgate-reads]
#           EVIDGATE_READS_SCALE [1 = pilot size; below 1 only to check the harness, never to quote a number]
#           EVIDGATE_READS_CLIENTS ["1 8 32" allocator concurrency]

HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../../.." && pwd)"
# shellcheck disable=SC2034 # read by lib-db.sh
EVG_DB_LABEL=reads
# shellcheck source=scripts/env/lib-db.sh
. "$ROOT/scripts/env/lib-db.sh"

DB="${EVIDGATE_READS_DB:-evidgate_reads_scratch}"
OUT="${EVIDGATE_READS_OUT:-/tmp/evidgate-reads}"
SCALE="${EVIDGATE_READS_SCALE:-1}"
CLIENTS="${EVIDGATE_READS_CLIENTS:-1 8 32}"
CONTAINER="${EVIDGATE_DB_CONTAINER-evidgate-dev-postgres}"
RUNS=7

[[ "$DB" =~ ^[a-z][a-z0-9_]*_scratch$ ]] || evg_db_die "EVIDGATE_READS_DB must end in _scratch (down drops it)"
[[ "$SCALE" =~ ^[0-9]+(\.[0-9]+)?$ ]] || evg_db_die "EVIDGATE_READS_SCALE must be a positive number"
evg_db_psql_init "$CONTAINER" "${EVIDGATE_DB_HOST:-127.0.0.1}" "${EVIDGATE_DB_PORT:-5432}" \
  "${EVIDGATE_DB_SUPERUSER:-postgres}" "${EVIDGATE_DB_SUPERUSER_PASSWORD:-postgres}"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

require_server() {
  if [[ -n "$CONTAINER" ]]; then
    [[ "$(docker inspect -f '{{.State.Running}}' "$CONTAINER" 2>/dev/null)" == true ]] ||
      evg_db_die "container $CONTAINER is not running"
  fi
}

# Prints the PREPARE of one stmt/*.sql file; the only edit to the product text is @name -> $n. An optional perl
# substitution derives a measurement-only variant and fails when it no longer matches the statement.
prepare_sql() {
  local name="$1" edit="${2:-}" suffix="${3:-}"
  SUFFIX="$suffix" EDIT="$edit" perl -e '
    my ($params, $body) = ("", "");
    while (<>) { if (/^-- params: ?(.*)/) { $params = $1 } elsif (!/^--/) { $body .= $_ } }
    chomp $body; $body =~ s/;\s*$//;
    if (length $ENV{EDIT}) {
      my $before = $body; local $_ = $body; eval "$ENV{EDIT}; 1" or die $@; $body = $_;
      die "the variant edit no longer matches the statement\n" if $body eq $before;
    }
    my ($i, @types) = (0);
    for (split / /, $params) {
      my ($p, $t) = split /:/, $_, 2; $i++; push @types, $t; $body =~ s/\@\Q$p\E\b/\$$i/g;
    }
    (my $id = "s_" . $ENV{NAME} . $ENV{SUFFIX}) =~ s/\W/_/g;
    print "prepare $id", (@types ? "(" . join(", ", @types) . ")" : ""), " as\n$body;\n";
  ' "$HERE/stmt/$name.sql"
}

prepares_for() {
  local row="$1" file name
  for file in "$HERE/stmt/$row"-*.sql; do
    [[ -e "$file" ]] || continue
    name="$(basename "$file" .sql)"
    NAME="$name" prepare_sql "$name"
  done
  if [[ "$row" == 02 ]]; then
    NAME=02-suite-detail prepare_sql 02-suite-detail "s/'params', v\\.params, //; s/, 'ordinal', m\\.ordinal\\)/)/" _slim
  fi
}

# Turns the `--@read label | call` and `--@write label | call` lines of a row file into measurement blocks: one
# EXPLAIN (ANALYZE, BUFFERS), one warm-up, then $RUNS timed executions, all rolled back. `--@stmt name` inserts
# the text of stmt/name.sql as it is.
expand() {
  awk -v runs="$RUNS" -v dir="$HERE/stmt" '
    BEGIN { role = "evidgate_app" }
    /^--@role / { role = $2; next }
    /^--@stmt / {
      file = dir "/" $2 ".sql"; found = 0
      while ((getline text < file) > 0) if (text !~ /^--/) { print text; found = 1 }
      if (!found) { print "missing statement file: " file > "/dev/stderr"; exit 1 }
      close(file); next
    }
    /^--@(read|write) / {
      write = ($1 == "--@write")
      line = $0; sub(/^--@(read|write) +/, "", line)
      at = index(line, " | ")
      if (at == 0) { print "bad measurement line: " $0 > "/dev/stderr"; exit 1 }
      label = substr(line, 1, at - 1); call = substr(line, at + 3)
      print "\\echo"; print "\\echo ### " label
      print "begin;"
      if (!write) print "set transaction read only;"
      print "set local role " role ";"
      print "select set_config(\047evidgate.org_id\047, :\047org\047, true) \\g /dev/null"
      if (!checked[role]++) {
        print "select current_user, current_setting(\047is_superuser\047) as superuser, row_security_active(\047public.project\047) as rls_active;"
      }
      if (write) print "savepoint m;"
      print "explain (analyze, buffers) " call ";"
      if (write) print "rollback to savepoint m;"
      print "\\o /dev/null"
      if (write) print "savepoint m;"
      print call ";"
      if (write) print "rollback to savepoint m;"
      for (i = 0; i < runs; i++) {
        if (write) print "savepoint m;"
        print "\\timing on"; print call ";"; print "\\timing off"
        if (write) print "rollback to savepoint m;"
      }
      print "\\o"; print "rollback;"
      next
    }
    { print }
  ' "$1"
}

# Appends median and max of the timed executions of every label, with the plan totals next to them.
summarise() {
  awk '
    /^### / { label = substr($0, 5); if (!(label in seen)) { seen[label] = 1; order[++n] = label }; next }
    /^== / { label = "" }
    /^Time: / && label != "" { v[label, ++count[label]] = $2 + 0 }
    /^ *Execution Time: / { exec_ms[label] = $3 }
    /Buffers: shared/ && !(label in buffers) { line = $0; sub(/^ +/, "", line); buffers[label] = line }
    END {
      print ""; print "== summary: warm client round trip in ms; explain_ms is the server time of the EXPLAIN run =="
      for (i = 1; i <= n; i++) {
        l = order[i]; c = count[l]
        if (c == 0) continue
        for (a = 1; a <= c; a++) s[a] = v[l, a]
        for (a = 2; a <= c; a++) { x = s[a]; for (b = a - 1; b > 0 && s[b] > x; b--) s[b + 1] = s[b]; s[b + 1] = x }
        median = (c % 2) ? s[(c + 1) / 2] : (s[c / 2] + s[c / 2 + 1]) / 2
        printf "%-62s n=%d median=%.3f max=%.3f explain_ms=%s  %s\n", l, c, median, s[c], exec_ms[l], buffers[l]
      }
    }' "$1" >"$WORK/summary"
  cat "$WORK/summary" >>"$1"
}

# Runs a shell command where the server's client tools are.
db_sh() {
  if [[ -n "$CONTAINER" ]]; then
    docker exec -i "$CONTAINER" sh -c "$1"
  else
    PGPASSWORD="$EVG_DB_SUPERUSER_PASSWORD" PGHOST="$EVG_DB_HOST" PGPORT="$EVG_DB_PORT" sh -c "$1"
  fi
}

# The allocator's own transaction (BEGIN, five statements, COMMIT) run by N clients against one project's counter:
# the only part of the row that is SQL. It commits, so the server's normal durability cost is in the number.
alloc_bench() {
  local script="$WORK/alloc.sql" org project name clients
  org="$(evg_db_psql "$DB" -At -c "select reads.id('org-t0')")"
  project="$(evg_db_psql "$DB" -At -c "select reads.id('project-t0')")"
  {
    printf 'begin;\nset local role evidgate_app;\n'
    for name in set-tenant prefix lock-timeout ensure allocate; do
      grep -v '^--' "$HERE/stmt/04-alloc-$name.sql" | sed -E 's/@([a-z_]+)/:\1/g'
      printf ';\n'
    done
    printf 'commit;\n'
  } >"$script"
  echo
  echo "== allocator transaction under concurrency (pgbench, one project, 200 transactions per client) =="
  for clients in $CLIENTS; do
    [[ "$clients" =~ ^[0-9]+$ ]] || evg_db_die "EVIDGATE_READS_CLIENTS must be numbers"
    db_sh "d=\$(mktemp -d) && trap 'rm -rf \"\$d\"' EXIT && cat >\"\$d/tx.sql\" &&
      pgbench -n -M extended -U '$EVG_DB_SUPERUSER' -c $clients -j $clients -t 200 -f \"\$d/tx.sql\" \
        -D org_id=$org -D project_id=$project -D id=00000000-0000-7000-8000-0000000000aa \
        -l --log-prefix=\"\$d/log\" '$DB' >\"\$d/out\" &&
      grep -E 'failed|tps' \"\$d/out\" >&2; cat \"\$d\"/log*" <"$script" 2>"$WORK/bench.err" >"$WORK/bench.log" ||
      { cat "$WORK/bench.err" >&2; evg_db_die "pgbench failed with $clients clients"; }
    cat "$WORK/bench.err"
    awk '{ print $3 / 1000 }' "$WORK/bench.log" | sort -n | awk -v c="$clients" '
      { v[NR] = $1 }
      END { printf "clients=%d transactions=%d median_ms=%.3f p95_ms=%.3f max_ms=%.3f\n",
              c, NR, v[int((NR + 1) / 2)], v[int((NR * 95 + 99) / 100)], v[NR] }'
  done
}

run_row() {
  local file="$1" row slug out
  slug="$(basename "$file" .sql)"
  row="${slug%%-*}"
  out="$OUT/$slug.txt"
  echo "row $slug -> $out"
  {
    printf '\\set scale %s\n\\timing off\n' "$SCALE"
    printf 'set client_min_messages = warning;\nset plan_cache_mode = force_custom_plan;\n'
    printf 'truncate public.organization, public.task cascade;\n'
    prepares_for "$row"
    expand "$file"
  } >"$WORK/row.sql"
  {
    echo "# $slug  scale=$SCALE  $(date -u +%Y-%m-%dT%H:%M:%SZ)  commit=$(git -C "$ROOT" rev-parse --short HEAD 2>/dev/null || echo unknown)"
    sed -n '/^--/!q; /^--@/q; p' "$file"
    evg_db_psql "$DB" -At -c "select version()" \
      -c "select name || '=' || setting from pg_settings where name in ('fsync','synchronous_commit','full_page_writes','shared_buffers','work_mem','max_connections') order by name"
    evg_db_psql "$DB" -P pager=off -f - <"$WORK/row.sql"
  } >"$out" 2>&1 || { tail -n 20 "$out" >&2; evg_db_die "row $slug failed (see $out)"; }
  summarise "$out"
  if [[ "$row" == 04 ]]; then
    alloc_bench >>"$out" 2>&1 || { tail -n 20 "$out" >&2; evg_db_die "allocator benchmark failed (see $out)"; }
  fi
}

case "${1:-}" in
  up)
    require_server
    mkdir -p "$OUT"
    EVIDGATE_DB_NAME="$DB" EVIDGATE_DB_CONTAINER="$CONTAINER" EVIDGATE_DB_INIT_SEED=0 \
      "$ROOT/scripts/dev/db-init.sh" >"$OUT/up.log" 2>&1 || { tail -n 20 "$OUT/up.log" >&2; evg_db_die "db-init failed"; }
    echo "scratch database $DB is migrated"
    ;;
  run)
    shift
    require_server
    "$HERE/check-statements.sh" >"$WORK/check" || { cat "$WORK/check" >&2; evg_db_die "statement drift"; }
    mkdir -p "$OUT"
    evg_db_psql "$DB" -f - <"$HERE/sql/00-setup.sql"
    rows=("$@")
    [[ ${#rows[@]} -gt 0 ]] || rows=(01 02 03 04 05 06 07)
    for row in "${rows[@]}"; do
      files=("$HERE/sql/$row"-*.sql)
      [[ -e "${files[0]}" ]] || evg_db_die "no row $row under sql/"
      run_row "${files[0]}"
    done
    ;;
  down)
    require_server
    printf 'drop database if exists :"db" with (force);\n' | evg_db_psql postgres -v db="$DB"
    echo "dropped $DB"
    ;;
  *)
    echo "usage: $0 up | run [NN ...] | down" >&2
    exit 2
    ;;
esac
