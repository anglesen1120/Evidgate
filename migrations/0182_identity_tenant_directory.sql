-- 0182_identity_tenant_directory.sql
--
-- What a staff operator may see of the organizations. The directory is the one read of organizations that
-- needs no support grant: a definer returns the id and the lifecycle status, nothing else, and records the
-- page on the platform audit chain in the same transaction. Usage totals stay grant-bound: the new scope
-- usage:read, which a request may name without any project, opens the organization-wide counters, the period
-- roll-ups and the assigned plan's ceiling of that one organization.
--
-- WHAT evidgate_operator GAINS. EXECUTE on evidgate.operator_organization_directory and
-- evidgate.operator_grant_usage_org; SELECT on the listed columns of public.quota_counter and
-- public.usage_plan_assignment; row policies on those two and public.usage_rollup that admit a row only under
-- a live grant naming usage:read for its organization.
--
-- LOCKS. `alter table public.platform_operator_audit` takes ACCESS EXCLUSIVE for a catalogue change and one
-- CHECK scan over a table that holds one row per operator act. `create policy` takes ACCESS EXCLUSIVE on the
-- three tables for a catalogue write only. `lock_timeout` bounds each wait.
--
-- ROLLBACK (application first): drop the three policies, the column grants and the two new functions; drop
-- the audit constraint and its two columns; restore 0181's support_grant_file, 0178's operator_grant_ok and
-- 0158's operator_grant_read_projects.
set local lock_timeout = '5s';

-- lint: audit-deferred read-or-trigger evidgate.operator_grant_usage_org, evidgate.operator_grant_ok, evidgate.operator_grant_read_projects

alter table public.platform_operator_audit
  add column if not exists page_limit integer,
  add column if not exists row_count integer,
  drop constraint if exists platform_operator_audit_directory_check,
  add constraint platform_operator_audit_directory_check
    check (action <> 'organization_directory.read'
           or coalesce(operator_id is not null and page_limit between 1 and 200
                       and row_count between 0 and page_limit, false));

-- One page of the directory in id order, with one more row when a further page exists. The audit row holds
-- the page size asked for and the number of organizations handed out, never their ids; a failed write fails
-- the whole call.
create or replace function evidgate.operator_organization_directory(
  p_token_hashes bytea[], p_after uuid, p_limit integer, p_request_id text)
returns table (outcome text, organization_id uuid, lifecycle_status text)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
  v_ids uuid[];
  v_statuses text[];
begin
  if evidgate.current_org_id() is not null then
    raise exception 'the organization directory is not read inside a tenant transaction' using errcode = '23514';
  end if;
  if p_limit is null or p_limit not between 1 and 200 then
    raise exception 'a directory page holds 1 to 200 organizations' using errcode = 'invalid_parameter_value';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::text;
    return;
  end if;

  -- coalesce, not `p_after is null or`: the keyset bound stays an index condition under a generic plan.
  select pg_catalog.array_agg(page.id order by page.id), pg_catalog.array_agg(page.status order by page.id)
    into v_ids, v_statuses
    from (
      select o.id, o.status
        from public.organization o
       where o.id > coalesce(p_after, '00000000-0000-0000-0000-000000000000'::uuid)
         and o.status <> 'deleted'
       order by o.id
       limit p_limit + 1) as page;

  insert into public.platform_operator_audit (actor, action, operator_id, page_limit, row_count, request_id)
  values (v_operator, 'organization_directory.read', v_operator, p_limit,
          least(coalesce(pg_catalog.cardinality(v_ids), 0), p_limit), p_request_id);

  return query
    select 'listed'::text, listed.id, listed.status
      from (select pg_catalog.unnest(v_ids) as id, pg_catalog.unnest(v_statuses) as status) as listed
     order by listed.id;
end
$$;

-- The organization whose usage the claimed grant opens, or null: a grant without usage:read opens no usage row.
create or replace function evidgate.operator_grant_usage_org() returns uuid
language sql
stable
security definer
set search_path = ''
as $$
  select g.org_id from evidgate.operator_current_grant() g where 'usage:read' = any (g.scopes)
$$;

-- usage:read ends in ':read' but opens usage rows only: it never counts as a read scope for the organization,
-- its projects or their content. billing:write is likewise read by the plan functions only.
create or replace function evidgate.operator_grant_read_projects() returns uuid[]
language sql
stable
security definer
set search_path = ''
as $$
  select coalesce(
    (select g.project_ids
       from evidgate.operator_current_grant() g
      where exists (
        select 1
          from pg_catalog.unnest(g.scopes) as s(scope)
         where s.scope <> 'usage:read'
           and pg_catalog.split_part(s.scope, ':', 2) in ('read', '*'))),
    '{}')
$$;

create or replace function evidgate.operator_grant_ok(p_org_id uuid, p_project_id uuid, p_action text)
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select coalesce(p_action in ('read', 'write'), false) and exists (
    select 1
      from evidgate.operator_current_grant() g
     where g.org_id = p_org_id
       and (p_project_id is null or p_project_id = any (g.project_ids))
       and exists (
         select 1
           from pg_catalog.unnest(g.scopes) as s(scope)
          where s.scope not in ('billing:write', 'usage:read')
            and (pg_catalog.split_part(s.scope, ':', 2) = '*'
                 or (pg_catalog.split_part(s.scope, ':', 2) = 'read') = (p_action = 'read'))))
$$;

revoke all on function evidgate.operator_organization_directory(bytea[], uuid, integer, text),
  evidgate.operator_grant_usage_org()
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.operator_organization_directory(bytea[], uuid, integer, text) to evidgate_operator;
grant execute on function evidgate.operator_grant_usage_org() to evidgate_operator;

grant select (org_id, project_id, period, metric, used, quota_limit, warned_at, blocked_at)
  on public.quota_counter to evidgate_operator;
grant select (org_id, seq, results_limit) on public.usage_plan_assignment to evidgate_operator;

-- A request names read scopes and billing:write; usage:read alone names no project.
create or replace function evidgate.support_grant_file(
  p_token_hashes bytea[],
  p_org_id uuid,
  p_scopes text[],
  p_project_ids uuid[],
  p_reason text,
  p_expires_at timestamptz,
  p_request_key text,
  p_request_hash bytea,
  p_request_id text,
  p_trace_id text)
returns table (outcome text, grant_id uuid, created_at timestamptz, expires_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_existing public.support_grant;
  v_id uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'support requests are not filed inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;

  -- One filing at a time per operator, so the replay lookup and the open-request cap cannot race.
  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('support_grant:' || v_operator::text));

  select g.* into v_existing
    from public.support_grant g
   where g.operator_user_id = v_operator and g.request_key = p_request_key;

  if v_existing.id is not null then
    if v_existing.request_hash = p_request_hash then
      return query select 'replayed'::text, v_existing.id, v_existing.created_at, v_existing.expires_at;
    else
      return query select 'key_conflict'::text, null::uuid, null::timestamptz, null::timestamptz;
    end if;
    return;
  end if;

  if p_expires_at is null or p_expires_at <= now() then
    return query select 'window_past'::text, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;
  if p_expires_at > now() + interval '72 hours' then
    return query select 'window_too_long'::text, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;

  if (select count(*) from public.support_grant g
       where g.operator_user_id = v_operator
         and g.approved_at is null and g.revoked_at is null and g.expires_at > now()) >= 20 then
    return query select 'too_many_open'::text, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;

  if p_scopes is null or cardinality(p_scopes) = 0
     or exists (select 1 from pg_catalog.unnest(p_scopes) as s(scope)
                 where s.scope is null or (s.scope !~ '^[a-z_]+:read$' and s.scope <> 'billing:write'))
     -- Usage totals belong to the organization, so a request for them alone names no project.
     or p_project_ids is null or cardinality(p_project_ids) > 100
     or (cardinality(p_project_ids) = 0) is distinct from
        (not exists (select 1 from pg_catalog.unnest(p_scopes) as s(scope) where s.scope is distinct from 'usage:read'))
  then
    raise exception 'a support request names read scopes or billing:write, and 1 to 100 projects, none for usage:read alone'
      using errcode = 'invalid_parameter_value';
  end if;

  -- An unknown org, a deleted org and a foreign project give one answer.
  if not exists (select 1 from public.organization o where o.id = p_org_id and o.status <> 'deleted')
     or (select count(*) from public.project p where p.org_id = p_org_id and p.id = any (p_project_ids))
        <> cardinality(p_project_ids) then
    return query select 'target_unknown'::text, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;

  v_id := pg_catalog.uuidv7();
  insert into public.support_grant
    (id, org_id, operator_user_id, scopes, project_ids, reason, expires_at, request_key, request_hash)
  values
    (v_id, p_org_id, v_operator, p_scopes, p_project_ids, p_reason, p_expires_at, p_request_key, p_request_hash);

  perform evidgate.audit_append_event(
    'platform_operator', 'support_grant.request', p_org_id, v_operator, 'support_grant', v_id::text,
    pg_catalog.jsonb_build_object('support_grant_id', v_id::text), p_request_id, p_trace_id, null);
  perform evidgate.support_access_event(p_org_id, null, v_operator, v_id, 'grant_requested', false, p_request_id);

  -- The request mail rides the same transaction as the request, so a filing that is not stored queues nothing and
  -- a replay (which returns above) queues no second one.
  insert into public.outbox (id, org_id, aggregate_type, aggregate_id, task_type, payload, idempotency_key)
  values (
    pg_catalog.uuidv7(), p_org_id, 'support_grant', v_id, 'identity.support_grant.notify',
    pg_catalog.jsonb_build_object('grant_id', v_id::text, 'kind', 'requested'),
    'identity:support_grant:' || v_id::text || ':requested');

  return query
    select 'filed'::text, g.id, g.created_at, g.expires_at
      from public.support_grant g
     where g.id = v_id;
end
$$;

drop policy if exists usage_rollup_operator_usage_read on public.usage_rollup;
create policy usage_rollup_operator_usage_read on public.usage_rollup for select to evidgate_operator
  using (org_id = (select evidgate.operator_grant_usage_org()));

-- Organization-wide counters only: no project counter is part of the usage read.
drop policy if exists quota_counter_operator_usage_read on public.quota_counter;
create policy quota_counter_operator_usage_read on public.quota_counter for select to evidgate_operator
  using (org_id = (select evidgate.operator_grant_usage_org()) and project_id is null);

drop policy if exists usage_plan_assignment_operator_usage_read on public.usage_plan_assignment;
create policy usage_plan_assignment_operator_usage_read on public.usage_plan_assignment for select to evidgate_operator
  using (org_id = (select evidgate.operator_grant_usage_org()));
