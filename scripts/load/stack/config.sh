#!/usr/bin/env bash
set -euo pipefail
# Prints the effective configuration a measurement ran under: host, .NET runtime and GC mode
# of the running Api and Worker, PostgreSQL settings, Npgsql connection settings (passwords
# redacted), container limits and the deployment-style overrides. up.sh stores it; run it
# again after a restart. Read-only.
#
# usage: scripts/load/stack/config.sh

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"
evg_load_env || true

section() { printf '\n== %s ==\n' "$1"; }

host_section() {
  section host
  date -u +%Y-%m-%dT%H:%M:%SZ
  uname -srm
  printf 'cpus %s\n' "$(nproc)"
  grep -E '^(MemTotal|MemAvailable)' /proc/meminfo
  printf 'loadavg %s\n' "$(cut -d' ' -f1-3 /proc/loadavg)"
  cat /proc/pressure/io 2>/dev/null || echo 'io pressure: n/a'
  printf 'source revision: %s\n' "${LOAD_SOURCE_REV:-not recorded (set LOAD_SOURCE_REV)}"
  dotnet --version
  node --version
}

# GC mode of one running host: the runtimeconfig the process started with, the DOTNET_ GC
# environment it inherited, and the GC threads it really has (server GC runs one per heap).
gc_section() {
  local name="$1" dll="$2" pid cfg
  section "runtime: $name"
  cfg="${dll%.dll}.runtimeconfig.json"
  jq -c '.runtimeOptions.configProperties' "$cfg"
  pid="$(lg_host_pid "$name")"
  if [ -z "$pid" ]; then
    echo "$name is not running"
    return 0
  fi
  printf 'pid %s\n' "$pid"
  printf 'GC environment overrides: %s\n' \
    "$(tr '\0' '\n' <"/proc/$pid/environ" | grep -E '^(DOTNET_|COMPlus_)(gc|GC|Tiered|TC_|ReadyToRun)' | tr '\n' ' ' || true)"
  printf 'server GC threads %s, background GC threads %s\n' \
    "$(grep -l 'Server GC' /proc/"$pid"/task/*/comm 2>/dev/null | wc -l)" \
    "$(grep -l 'Background GC' /proc/"$pid"/task/*/comm 2>/dev/null | wc -l)"
}

postgres_section() {
  section postgres
  lg_psql -At -c "select version()"
  # current_setting carries the unit: setting || unit reads 16384 pages of 8kB as "163848kB".
  lg_psql -At -F ' = ' -c "select name, current_setting(name) || ' (' || source || ')'
    from pg_settings where name in ('max_connections', 'shared_buffers', 'work_mem', 'effective_cache_size',
      'fsync', 'synchronous_commit', 'full_page_writes', 'wal_sync_method', 'wal_level', 'max_wal_size',
      'checkpoint_timeout', 'wal_compression', 'track_io_timing', 'compute_query_id', 'shared_preload_libraries',
      'pg_stat_statements.track', 'autovacuum', 'random_page_cost', 'effective_io_concurrency', 'jit')
    order by name"
}

# Every connection string the hosts read, as the process sees it: no pool key means the
# Npgsql defaults. The name list is the data sources of the two hosts.
npgsql_section() {
  section "npgsql connection strings (password redacted)"
  local pair var host dsn
  for pair in api:EVIDGATE__DATABASE__CONNECTIONSTRING api:EVIDGATE__OPERATOR__CONNECTIONSTRING \
    api:EVIDGATE__OPERATOR__DATACONNECTIONSTRING worker:EVIDGATE__DATABASE__CONNECTIONSTRING \
    worker:EVIDGATE__TASKS__WORKERCONNECTIONSTRING worker:EVIDGATE__TASKS__SWEEPCONNECTIONSTRING; do
    host="${pair%%:*}"
    var="${pair#*:}"
    dsn="${!var:-}"
    printf '%s %s: %s\n' "$host" "$var" "$(printf '%s' "$dsn" | lg_redact_dsn)"
    if ! printf '%s' "$dsn" | grep -Eiq 'pool|timeout|multiplex|lifetime'; then
      echo '  no pool or timeout key: Npgsql defaults apply (Maximum Pool Size 100, Minimum 0, Timeout 15 s, Command Timeout 30 s)'
    fi
  done
  echo 'connections now, by role and state:'
  lg_psql -At -F ' ' -c "select usename, state, count(*) from pg_stat_activity
    where datname = '$LG_DB' group by 1, 2 order by 1, 2"
}

limits_section() {
  section "containers and overrides"
  local name
  for name in "$EVG_PG_CONTAINER" evidgate-dev-seaweedfs; do
    docker inspect -f '{{.Name}} memory-limit={{.HostConfig.Memory}} (0 = none) nano-cpus={{.HostConfig.NanoCpus}} image={{.Config.Image}}' "$name" 2>/dev/null \
      || echo "$name: not running"
  done
  printf 'LOAD_EXTRA_ENV: %s\n' "${LOAD_EXTRA_ENV:-none}"
  printf 'ASPNETCORE_ENVIRONMENT=%s DOTNET_ENVIRONMENT=%s\n' "${ASPNETCORE_ENVIRONMENT:-}" "${DOTNET_ENVIRONMENT:-}"
  echo 'EVIDGATE__ settings of the hosts that tune limits (secrets excluded):'
  env | grep -E '^EVIDGATE__(INGESTION|USAGE|API__INGRESS|IDENTITY__RATELIMITS|TASKS__[A-Z]*(INTERVAL|SIZE|CONCURRENCY|MILLISECONDS)|TELEMETRY)' \
    | grep -Ev 'CONNECTIONSTRING|PASSWORD|SECRET|PEPPER|KEY|TOKEN' | sort || echo '  none set: every limit is its default'
}

host_section
gc_section api "$LG_APP_DIR/api/Evidgate.Api.dll"
gc_section worker "$LG_APP_DIR/worker/Evidgate.Worker.dll"
postgres_section
npgsql_section
limits_section
