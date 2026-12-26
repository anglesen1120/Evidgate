#!/usr/bin/env bash
set -euo pipefail
# Seeds the synthetic tenants of a load run and writes the fixture the generator reads.
#
# Every tenant is one run of the Migrator's own `seed-dev --with-token` (tenant, project,
# catalog suite revision, case, environment revision, ingest token, sample policy revision
# activated in advisory mode). That command always seeds the same ids, so for tenant k the
# two seed source files are rewritten in place (the last id group and the org/project slugs),
# built and run, and restored byte for byte afterwards. Nothing is committed and no
# production code changes; the copy of the checkout on the load host is the one patched.
#
# Burst tenants carry a results quota counter far above the burst; the quota tenant carries
# one that is already used up (used = limit), which is what the 429 refusal case needs.
#
# usage: scripts/load/stack/seed.sh [--burst-producers 4,1] [--burst-limit N] [--quota-limit N]
#   --burst-producers  producers per burst tenant, one entry per tenant [4,1]: a tenant with
#                      several producers contends its own run rows, one producer does not
#   --burst-limit      results limit of a burst tenant's counters [100000000]
#   --quota-limit      limit and used of the quota tenant's counter [1000]
# output (in the run directory): fixture.json, tokens.env (mode 0600, one
# EVIDGATE_LOAD_TOKEN_<k>=<secret> per tenant; load it with `set -a; . tokens.env; set +a`)

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
# shellcheck source=common.sh
. "$SCRIPT_DIR/common.sh"

SEED_DIR="$EVG_ROOT/src/Evidgate.Migrator"
SEED_FILES=(DevSeed.cs DevSeedCatalog.cs)
BACKUP_DIR="$LG_RUN_DIR/seed-original"
FRAGMENTS="$LG_RUN_DIR/fixture.d"
TOKENS_FILE="$LG_RUN_DIR/tokens.env"

# Puts the original seed sources back (and touches them, so the next build recompiles them
# instead of keeping the patched binary).
restore_sources() {
  local file
  [ -d "$BACKUP_DIR" ] || return 0
  for file in "${SEED_FILES[@]}"; do
    if [ -f "$BACKUP_DIR/$file" ]; then
      cp "$BACKUP_DIR/$file" "$SEED_DIR/$file"
      touch "$SEED_DIR/$file"
    fi
  done
  rm -rf "$BACKUP_DIR"
}

# Tenant k (1..15): the last id group 00000000d00N becomes 0000000<k>d00N, slugs follow.
patch_sources() {
  local k="$1" hex file
  hex="$(printf '%x' "$k")"
  mkdir -p "$BACKUP_DIR"
  for file in "${SEED_FILES[@]}"; do
    cp "$SEED_DIR/$file" "$BACKUP_DIR/$file"
    sed -E -e "s/00000000d00([0-9])/0000000${hex}d00\\1/g" \
      -e "s/dev-org/load-org-$k/g" -e "s/dev-project/load-project-$k/g" \
      -e "s/Dev Org/Load Org $k/g" -e "s/Dev Project/Load Project $k/g" \
      "$BACKUP_DIR/$file" >"$SEED_DIR/$file"
  done
}

# Runs the seed with the patched sources and keeps the output: the secret line goes to the
# tokens file, every other line is shown.
run_seed() {
  local k="$1" out minted
  out="$(DOTNET_ENVIRONMENT=Development dotnet run --project "$SEED_DIR" -- seed-dev --with-token)" \
    || die "seed-dev failed for tenant $k"
  minted="$(printf '%s\n' "$out" | grep '^EVIDGATE_DEV_TOKEN=' | cut -d= -f2- || true)"
  printf '%s\n' "$out" | grep -v '^EVIDGATE_DEV_TOKEN=' || true
  [ -n "$minted" ] || die "no ingest token was printed for tenant $k: a live token exists already (up.sh --reset gives a clean database)"
  printf 'EVIDGATE_LOAD_TOKEN_%s=%s\n' "$k" "$minted" >>"$TOKENS_FILE"
  SEED_OUT="$out"
}

# Writes the fixture fragment of tenant k and its quota counters.
record_tenant() {
  local k="$1" name="$2" role="$3" producers="$4" org project case_id suite_rev case_rev env_rev env_key used limit scopes
  org="$(lg_psql -At -c "select id from public.organization where slug = 'load-org-$k'")"
  project="$(lg_psql -At -c "select id from public.project where slug = 'load-project-$k' and org_id = '$org'")"
  case_id="$(lg_psql -At -c "select annotation_id from public.test_case where project_id = '$project'")"
  suite_rev="$(printf '%s\n' "$SEED_OUT" | sed -n 's/.*suite_revision_id=\([0-9a-f-]*\).*/\1/p')"
  case_rev="$(printf '%s\n' "$SEED_OUT" | sed -n 's/.*case_revision_id=\([0-9a-f-]*\).*/\1/p')"
  env_rev="$(printf '%s\n' "$SEED_OUT" | sed -n 's/.*environment_revision_id=\([0-9a-f-]*\).*/\1/p')"
  env_key="$(printf '%s\n' "$SEED_OUT" | sed -n 's/.*environment_key=\([A-Za-z0-9_.-]*\).*/\1/p')"
  local value
  for value in "$org" "$project" "$case_id" "$suite_rev" "$case_rev" "$env_rev" "$env_key"; do
    [ -n "$value" ] || die "tenant $k: the seed output or the database lacks an id the fixture needs"
  done
  jq -n --arg name "$name" --arg role "$role" --argjson producers "$producers" --arg project "$project" \
    --arg suite "$suite_rev" --arg case_rev "$case_rev" --arg case_id "$case_id" --arg env_rev "$env_rev" \
    --arg env_key "$env_key" --arg token "EVIDGATE_LOAD_TOKEN_$k" \
    '{name: $name, synthetic: true, role: $role, producers: $producers, projectId: $project,
      suiteRevisionId: $suite, caseRevisionId: $case_rev, caseId: $case_id,
      environmentRevisionId: $env_rev, targetEnv: $env_key, tokenEnv: $token}' >"$FRAGMENTS/$k.json"
  if [ "$role" = quota ]; then
    used="$QUOTA_LIMIT" limit="$QUOTA_LIMIT" scopes=org
  else
    used=0 limit="$BURST_LIMIT" scopes=both
  fi
  lg_psql -v org="$org" -v project="$project" -v used="$used" -v quota_limit="$limit" -v scopes="$scopes" \
    <"$SCRIPT_DIR/seed-limits.sql"
  info "tenant $k ($name, $role, $producers producer(s)) project $project seeded"
}

seed_tenant() {
  local k="$1" name="$2" role="$3" producers="$4"
  if [ -f "$FRAGMENTS/$k.json" ] && grep -q "^EVIDGATE_LOAD_TOKEN_$k=" "$TOKENS_FILE" 2>/dev/null; then
    info "tenant $k ($name) is already seeded; its fixture entry and token are kept"
    return 0
  fi
  patch_sources "$k"
  run_seed "$k"
  restore_sources
  record_tenant "$k" "$name" "$role" "$producers"
}

PRODUCERS="4,1"
BURST_LIMIT=100000000
QUOTA_LIMIT=1000
while [ "$#" -gt 0 ]; do
  case "$1" in
    --burst-producers) PRODUCERS="${2:?--burst-producers needs a list}"; shift 2 ;;
    --burst-limit) BURST_LIMIT="${2:?--burst-limit needs a number}"; shift 2 ;;
    --quota-limit) QUOTA_LIMIT="${2:?--quota-limit needs a number}"; shift 2 ;;
    -h | --help) sed -n '3,21p' "$0"; exit 0 ;;
    *) die "unexpected argument '$1' (try --help)" ;;
  esac
done
case "$BURST_LIMIT$QUOTA_LIMIT" in *[!0-9]*) die "limits must be whole numbers" ;; esac

lg_prepare_dirs
lg_load_env
mkdir -p "$FRAGMENTS"
touch "$TOKENS_FILE"
chmod 600 "$TOKENS_FILE"
trap restore_sources EXIT INT TERM
restore_sources

IFS=, read -r -a counts <<<"$PRODUCERS"
[ "${#counts[@]}" -ge 1 ] && [ "${#counts[@]}" -le 14 ] || die "1 to 14 burst tenants are supported"
letters=(a b c d e f g h i j k l m n)
k=0
for producers in "${counts[@]}"; do
  case "$producers" in '' | *[!0-9]* | 0) die "producer counts must be whole numbers of at least 1" ;; esac
  k=$((k + 1))
  seed_tenant "$k" "org-${letters[$((k - 1))]}" burst "$producers"
done
k=$((k + 1))
seed_tenant "$k" org-quota quota 1

files=()
for n in $(seq 1 "$k"); do
  files+=("$FRAGMENTS/$n.json")
done
jq -s '{tenants: .}' "${files[@]}" >"$LG_RUN_DIR/fixture.json"
info "fixture $LG_RUN_DIR/fixture.json ($(jq '.tenants | length' "$LG_RUN_DIR/fixture.json") tenants), tokens $TOKENS_FILE (mode 0600)"
