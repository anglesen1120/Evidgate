-- 0171_identity_api_token_audit_actor.sql
-- Why: a project API token authenticates a request, so the audit trail needs an actor type for it, and the
--   bearer check needs to know whether the account that created the token is still active.
-- What: audit_log_actor_type_check also admits 'api_token'; evidgate.api_token_creator_disabled.
-- Order: the migrator refuses a gap, so 0169 and 0170 must land first.
set local lock_timeout = '5s';

-- Added NOT VALID and left so: every existing row satisfied the narrower list this replaces, and a
-- validating scan here would hold ACCESS EXCLUSIVE on audit_log.
alter table public.audit_log
  drop constraint if exists audit_log_actor_type_check,
  add constraint audit_log_actor_type_check check (actor_type in (
    'user', 'ci_producer', 'agent', 'platform_operator', 'system', 'api_token')) not valid;

-- lint: audit-deferred read-only evidgate.api_token_creator_disabled
--
-- The app role holds no privilege on public."user". This takes a token id, never a user id, and answers only
-- inside the current organization, so it cannot be asked about an arbitrary account. An unknown or foreign
-- token counts as disabled.
create or replace function evidgate.api_token_creator_disabled(p_token_id uuid)
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select coalesce(
    (select u.status <> 'active'
       from public.api_token t
       join public.membership m on m.org_id = t.org_id and m.id = t.created_by
       join public."user" u on u.id = m.user_id
      where t.id = p_token_id
        and t.org_id = evidgate.current_org_id()),
    true)
$$;

revoke all on function evidgate.api_token_creator_disabled(uuid) from public;
grant execute on function evidgate.api_token_creator_disabled(uuid) to evidgate_app;
