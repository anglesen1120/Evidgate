#!/usr/bin/env bash
set -euo pipefail
# Runs a command on Node 26, which the repository requires (.npmrc engine-strict, engines
# ">=26 <27") and the load host does not have installed. It changes nothing on the host: it
# uses a Node 26 directory that is already unpacked (LOAD_NODE_DIR, default
# ~/.local/node-26.13.0), else the digest-pinned node:26 image the Api image builds its
# console with, on the host network so that 127.0.0.1 is the Api.
#
# usage: scripts/load/stack/node26.sh npm ci
#        scripts/load/stack/node26.sh npm run build -w @evidgate/load-generator
#        scripts/load/stack/node26.sh node scripts/load/dist/main.js burst --host 127.0.0.1:8080 ...
# The command runs in the checkout root, so relative paths are relative to it; files it reads
# or writes must be under the checkout or LOAD_RUN_DIR. In image mode the
# EVIDGATE_LOAD_TOKEN_<k> variables of the calling shell are passed through by name.

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

[ "$#" -gt 0 ] || die "usage: node26.sh <command> [args...]"
lg_prepare_dirs
cd "$EVG_ROOT"
export HUSKY=0

if [ -x "$LG_NODE_DIR/bin/node" ]; then
  version="$("$LG_NODE_DIR/bin/node" --version)"
  case "$version" in
    v26.*) PATH="$LG_NODE_DIR/bin:$PATH" exec "$@" ;;
    *) die "$LG_NODE_DIR holds Node $version, not 26" ;;
  esac
fi

image="$(sed -n 's/^FROM .* \(node:26[^ ]*@sha256:[0-9a-f]\{64\}\) AS .*/\1/p' "$EVG_ROOT/infra/docker/Dockerfile.api" | head -n1)"
[ -n "$image" ] || die "no pinned node:26 image found in infra/docker/Dockerfile.api"
env_flags=(-e HOME=/tmp -e HUSKY=0)
while read -r name; do
  env_flags+=(-e "$name")
done < <(compgen -e | grep '^EVIDGATE_LOAD_TOKEN_' || true)
info "no Node 26 under $LG_NODE_DIR; running in $image"
exec docker run --rm --network host --user "$(id -u):$(id -g)" "${env_flags[@]}" \
  -v "$EVG_ROOT:$EVG_ROOT" -v "$LG_RUN_DIR:$LG_RUN_DIR" -w "$EVG_ROOT" "$image" "$@"
