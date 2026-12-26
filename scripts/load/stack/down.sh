#!/usr/bin/env bash
set -euo pipefail
# Stops what up.sh and sample.sh started in this run directory: the sampler, the Api and the
# Worker, then the postgres and seaweedfs containers (and the observability profile, if it
# was started). Data volumes stay unless --volumes is given. A container that was not created
# with the load override belongs to another stack and is left alone.
#
# usage: scripts/load/stack/down.sh [--volumes] [--purge-binaries]

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

volumes=()
purge=false
for arg in "$@"; do
  case "$arg" in
    --volumes) volumes=(-v) ;;
    --purge-binaries) purge=true ;;
    -h | --help)
      sed -n '3,8p' "$0"
      exit 0
      ;;
    *) die "unexpected argument '$arg' (try --help)" ;;
  esac
done

"$SCRIPT_DIR/sample.sh" stop >/dev/null 2>&1 || true
evg_stop_hosts
if docker inspect -f '{{index .Config.Labels "com.docker.compose.project.config_files"}}' "$EVG_PG_CONTAINER" 2>/dev/null \
  | grep -vq compose.pgss.yml; then
  die "container $EVG_PG_CONTAINER belongs to another stack; it was not stopped"
fi
COMPOSE_PROFILES=observability lg_compose down "${volumes[@]}"
[ "${#volumes[@]}" -eq 0 ] || lg_forget_seed
if [ "$purge" = true ]; then
  rm -rf "$LG_APP_DIR"
fi
info "load stack stopped${volumes:+ (volumes deleted)}"
