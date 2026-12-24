-- 0185_identity_ci_producer_catalog_write.sql
--
-- WHY: `evidgate catalog push` registers a customer's own tests and suites from CI with the short-lived `ci_producer`
-- token. The route (`POST /v1/projects/{p}/case-registrations`) needs `case:write`, and `suite:write` when the push
-- carries a suites manifest, so `ci_producer` has to be able to hold both. They are opt-in: a token only carries what
-- its ingest token stores, and a default or existing ingest token keeps the five codes it has.
--
-- WHAT: two grant rows and one constraint change.
--
--   * `role_permission` gains (`ci_producer`, `case:write`) and (`ci_producer`, `suite:write`) on the built-in role
--     only; both permissions are 0010's rows. `SeedMatrixTests.RolesMatchOverview` diffs the grants against
--     `contracts/permissions.json`, and `PermissionEvaluator.ServiceRoleCeiling` carries the same list in code.
--   * `ingest_token_scopes_check` widens from five codes to seven. The menu of an ingest token is the `ci_producer`
--     set, so a token that could not carry the two codes could not mint a producer token with them. Existing rows
--     already satisfy the wider check, so it is replaced without a backfill: no stored token changes, and none gains
--     a scope. Only a token created after this file may name the two new codes, and only by a caller who holds them.
--
-- ORDER: additive for every existing reader. Every API and Worker pod must run the new code before an ingest token
-- carrying the new codes is created: a pod on the previous build does not know them and refuses the exchanged token.
--
-- ROLLBACK: the CLI first. The seven-code constraint must stay once any token carries `case:write` or `suite:write`,
-- because narrowing it would leave those rows invalid. The grants may stay: a permission no token claims grants nothing.

set local lock_timeout = '5s';

do $seed$
declare
  grants jsonb := '[
    {"role_code": "ci_producer", "permission_code": "case:write"},
    {"role_code": "ci_producer", "permission_code": "suite:write"}
  ]'::jsonb;
begin
  insert into public.role_permission (id, org_id, role_id, permission_code)
  select uuidv7(), null, r.id, granted.permission_code
    from jsonb_to_recordset(grants) as granted(role_code text, permission_code text)
    join public.role r on r.org_id is null and r.code = granted.role_code
  on conflict (role_id, permission_code) do nothing;
end
$seed$;

alter table public.ingest_token drop constraint if exists ingest_token_scopes_check;
alter table public.ingest_token
  add constraint ingest_token_scopes_check check (
    cardinality(scopes) between 1 and 7
    and scopes <@ array['event:write', 'artifact:write', 'run:create', 'decision:read', 'suite:plan_read',
                        'case:write', 'suite:write']::text[]);
