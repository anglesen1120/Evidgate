-- 0215_identity_sign_up.sql
-- Why: a person with no invitation may sign up and own a workspace, only while staff keep the door open, only up
--   to the ceilings staff set, and only after accepting the released terms and privacy notice.
-- What: public.sign_up_switch (one platform row), public.self_signup (which workspaces are self-made, one per
--   account), public.legal_acceptance (what was accepted, append-only), the sign-up shape of
--   public.usage_plan_assignment, five functions, and self_signed_up in the operator directory.
-- Guards: no switch row means shut. evidgate.sign_up_admit is the only writer of self_signup: it takes the
--   advisory lock (class 7427) to the end of its transaction, so the switch and both ceilings are counted by one
--   sign-up at a time, and a shut never passes an admission. A plan is assigned without a support grant only to
--   the self-made organization of the open transaction, once, as its first assignment.
--
--   | Role                   | Object                                                   | Privileges     |
--   | ---------------------- | -------------------------------------------------------- | -------------- |
--   | evidgate_app           | evidgate_resolve.sign_up_open, evidgate.sign_up_admit,   | EXECUTE        |
--   |                        | evidgate.usage_plan_assign_sign_up                       |                |
--   | evidgate_app           | public.self_signup                                       | SELECT         |
--   | evidgate_app           | public.legal_acceptance                                  | SELECT, INSERT |
--   | evidgate_operator_auth | evidgate.sign_up_switch_{read,set}_operator              | EXECUTE        |
--   | every runtime role     | public.sign_up_switch                                    | none           |
--
-- Lock: three new tables; ACCESS EXCLUSIVE on usage_plan_assignment (one column with a constant default, two
--   dropped NOT NULLs, two checks, one scan) and on platform_operator_audit (two columns, two checks, one scan);
--   lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: shut the switch and roll the API back. The tables and functions may stay. The previous build reads
--   the directory by column name, so the added column does not reach it.
set local lock_timeout = '5s';

create table if not exists public.sign_up_switch (
  scope text not null,
  is_open boolean not null,
  max_total integer not null,
  max_per_day integer not null,
  reason text not null,
  set_by uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint sign_up_switch_pkey primary key (scope),
  constraint sign_up_switch_scope_check check (scope = 'platform'),
  constraint sign_up_switch_total_check check (max_total between 0 and 100000),
  constraint sign_up_switch_per_day_check check (max_per_day between 0 and 100000),
  constraint sign_up_switch_reason_check check (char_length(reason) between 1 and 500 and btrim(reason) <> ''),
  constraint sign_up_switch_set_by_fk foreign key (set_by) references public.platform_operator (id),
  constraint sign_up_switch_version_check check (version >= 1)
);

drop trigger if exists sign_up_switch_set_updated_at_and_version on public.sign_up_switch;
create trigger sign_up_switch_set_updated_at_and_version
  before update on public.sign_up_switch
  for each row execute function public.set_updated_at_and_version();

create table if not exists public.self_signup (
  id uuid not null,
  org_id uuid not null,
  user_id uuid not null,
  created_at timestamptz not null default now(),
  constraint self_signup_pkey primary key (id),
  constraint self_signup_org_id_key unique (org_id, id),
  constraint self_signup_org_key unique (org_id),
  -- One self-made workspace per account.
  constraint self_signup_user_key unique (user_id),
  constraint self_signup_org_fk foreign key (org_id) references public.organization (id),
  constraint self_signup_user_fk foreign key (user_id) references public."user" (id)
);
create index if not exists self_signup_created_at_idx on public.self_signup (created_at);

create table if not exists public.legal_acceptance (
  id uuid not null,
  org_id uuid not null,
  user_id uuid not null,
  document text not null,
  version text not null,
  sha256 text not null,
  language text not null,
  accepted_at timestamptz not null default now(),
  constraint legal_acceptance_pkey primary key (id),
  constraint legal_acceptance_org_id_key unique (org_id, id),
  constraint legal_acceptance_once_key unique (org_id, user_id, document, version),
  constraint legal_acceptance_org_fk foreign key (org_id) references public.organization (id),
  constraint legal_acceptance_user_fk foreign key (user_id) references public."user" (id),
  constraint legal_acceptance_document_check check (document in ('terms', 'privacy')),
  constraint legal_acceptance_version_check check (version ~ '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$'),
  constraint legal_acceptance_sha256_check check (sha256 ~ '^[0-9a-f]{64}$'),
  constraint legal_acceptance_language_check check (language in ('vi', 'en'))
);
create index if not exists legal_acceptance_user_idx on public.legal_acceptance (user_id);

create or replace function evidgate.sign_up_record_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    -- DELETE is the owner's erasure path only.
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception '% is append-only', tg_table_name using errcode = '23514';
  end
  $$;
revoke all on function evidgate.sign_up_record_guard() from public;

drop trigger if exists self_signup_append_only on public.self_signup;
create trigger self_signup_append_only
  before update or delete on public.self_signup
  for each row execute function evidgate.sign_up_record_guard();
drop trigger if exists legal_acceptance_append_only on public.legal_acceptance;
create trigger legal_acceptance_append_only
  before update or delete on public.legal_acceptance
  for each row execute function evidgate.sign_up_record_guard();

alter table public.sign_up_switch enable row level security;
alter table public.sign_up_switch force row level security;
alter table public.self_signup enable row level security;
alter table public.self_signup force row level security;
alter table public.legal_acceptance enable row level security;
alter table public.legal_acceptance force row level security;

drop policy if exists sign_up_switch_owner on public.sign_up_switch;
create policy sign_up_switch_owner on public.sign_up_switch
  for all to evidgate_owner using (true) with check (true);
-- FOR ALL although the app is only granted SELECT: the startup isolation self-check wants every command scoped.
drop policy if exists self_signup_app_tenant on public.self_signup;
create policy self_signup_app_tenant on public.self_signup
  for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists self_signup_owner on public.self_signup;
create policy self_signup_owner on public.self_signup
  for all to evidgate_owner using (true) with check (true);
drop policy if exists legal_acceptance_app_tenant on public.legal_acceptance;
create policy legal_acceptance_app_tenant on public.legal_acceptance
  for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists legal_acceptance_owner on public.legal_acceptance;
create policy legal_acceptance_owner on public.legal_acceptance
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges hand the app and operator roles rights on every new table.
revoke all on public.sign_up_switch, public.self_signup, public.legal_acceptance
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant select on public.self_signup to evidgate_app;
grant select, insert on public.legal_acceptance to evidgate_app;

-- The public start of a sign-up asks this before it sends anyone to the provider; the admission asks again.
-- lint: audit-deferred read-or-trigger evidgate_resolve.sign_up_open
create or replace function evidgate_resolve.sign_up_open()
  returns boolean
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select coalesce((select s.is_open from public.sign_up_switch s where s.scope = 'platform'), false)
  $$;
revoke all on function evidgate_resolve.sign_up_open() from public;
grant execute on function evidgate_resolve.sign_up_open() to evidgate_app;

-- Admits the open transaction's new organization as the one self-made workspace of p_user_id, or says why not:
-- 'already' (the account has one), 'closed' (shut, or no switch row), 'full' (a ceiling is reached).
-- The caller writes the audit rows in the same transaction.
-- lint: audit-deferred app-transaction-audit evidgate.sign_up_admit
create or replace function evidgate.sign_up_admit(p_org_id uuid, p_user_id uuid)
  returns text
  language plpgsql
  volatile
  security definer
  set search_path = ''
  set lock_timeout = '5000'
  as $$
  declare
    v_switch public.sign_up_switch%rowtype;
  begin
    if p_org_id is null or p_org_id is distinct from evidgate.current_org_id() then
      raise exception 'a sign-up is admitted inside its own tenant transaction' using errcode = '23514';
    end if;
    -- The caller sets its own tenant, so only a workspace nobody belongs to yet can be claimed.
    if exists (select 1 from public.membership m where m.org_id = p_org_id) then
      raise exception 'only a new workspace is admitted' using errcode = '23514';
    end if;

    perform pg_catalog.pg_advisory_xact_lock(7427, pg_catalog.hashtext('platform'));

    -- Read after the lock: volatile plpgsql takes a fresh snapshot, so every admission before this one is seen.
    if exists (select 1 from public.self_signup s where s.user_id = p_user_id) then
      return 'already';
    end if;
    select s.* into v_switch from public.sign_up_switch s where s.scope = 'platform';
    if not coalesce(v_switch.is_open, false) then
      return 'closed';
    end if;
    if (select count(*) from public.self_signup) >= v_switch.max_total
       or (select count(*) from public.self_signup s
            where s.created_at > pg_catalog.clock_timestamp() - interval '24 hours') >= v_switch.max_per_day then
      return 'full';
    end if;

    insert into public.self_signup (id, org_id, user_id, created_at)
    values (pg_catalog.uuidv7(), p_org_id, p_user_id, pg_catalog.clock_timestamp());
    return 'admitted';
  end
  $$;
revoke all on function evidgate.sign_up_admit(uuid, uuid)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.sign_up_admit(uuid, uuid) to evidgate_app;

-- A sign-up's assignment names no operator and no support grant; every other one still names both.
alter table public.usage_plan_assignment
  add column if not exists source text not null default 'operator',
  alter column grant_id drop not null,
  alter column operator_id drop not null,
  drop constraint if exists usage_plan_assignment_source_check,
  add constraint usage_plan_assignment_source_check check (source in ('operator', 'sign_up')),
  drop constraint if exists usage_plan_assignment_provenance_check,
  add constraint usage_plan_assignment_provenance_check check (
    (source = 'operator' and grant_id is not null and operator_id is not null)
    or (source = 'sign_up' and grant_id is null and operator_id is null and seq = 1));

-- Binds a self-made organization to the newest revision of the plan named p_code and audits it as the person who
-- signed up. 'no_plan' when no plan has the code. The caller names the code: the API passes the configured one.
create or replace function evidgate.usage_plan_assign_sign_up(p_org_id uuid, p_code text, p_assignment_id uuid)
  returns table (outcome text, plan_revision_id uuid, ai_credit_limit_micro bigint)
  language plpgsql
  volatile
  security definer
  set search_path = ''
  set lock_timeout = '2000'
  as $$
  #variable_conflict use_column
  declare
    v_revision public.usage_plan_revision%rowtype;
    v_user uuid;
  begin
    if p_org_id is null or p_org_id is distinct from evidgate.current_org_id() then
      raise exception 'a sign-up plan is assigned inside its own tenant transaction' using errcode = '23514';
    end if;
    select s.user_id into v_user from public.self_signup s where s.org_id = p_org_id;
    if v_user is null
       or exists (select 1 from public.usage_plan_assignment a where a.org_id = p_org_id) then
      raise exception 'only a new self-made organization takes the sign-up plan' using errcode = '23514';
    end if;

    perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('usage_plan'), pg_catalog.hashtext(p_org_id::text));

    select r.* into v_revision
      from public.usage_plan_revision r
     where r.code = p_code
     order by r.seq desc
     limit 1;
    if v_revision.id is null then
      return query select 'no_plan'::text, null::uuid, null::bigint;
      return;
    end if;

    insert into public.usage_plan_assignment
      (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, request_key, request_hash, source)
    values
      (p_assignment_id, p_org_id, 1, v_revision.id, v_revision.results_limit, v_revision.ai_credit_limit_micro,
       'self_sign_up', pg_catalog.sha256(pg_catalog.convert_to('self_sign_up:' || p_code, 'UTF8')), 'sign_up');

    perform evidgate.audit_append_event(
      'user', 'plan.assign', p_org_id, v_user, 'plan_assignment', p_assignment_id::text,
      pg_catalog.jsonb_strip_nulls(pg_catalog.jsonb_build_object(
        'plan_revision_id', v_revision.id::text,
        'results_limit', v_revision.results_limit::text,
        'ai_credit_limit_micro', v_revision.ai_credit_limit_micro::text)),
      null, null, null);

    return query select 'assigned'::text, v_revision.id, v_revision.ai_credit_limit_micro;
  end
  $$;
revoke all on function evidgate.usage_plan_assign_sign_up(uuid, text, uuid)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.usage_plan_assign_sign_up(uuid, text, uuid) to evidgate_app;

alter table public.platform_operator_audit
  add column if not exists sign_up_max_total integer,
  add column if not exists sign_up_max_per_day integer,
  drop constraint if exists platform_operator_audit_reason_check,
  add constraint platform_operator_audit_reason_check check (
    reason is null
    or reason in ('disabled', 'tenant_mismatch')
    or (action = 'service_identity.revoke_all' and char_length(reason) between 1 and 500)
    or (action in ('hosted_execution.stop', 'hosted_execution.open') and char_length(reason) between 1 and 500)
    or (action in ('sign_up.open', 'sign_up.close') and char_length(reason) between 1 and 500)),
  drop constraint if exists platform_operator_audit_sign_up_check,
  add constraint platform_operator_audit_sign_up_check check (
    action not like 'sign\_up.%'
    or coalesce(operator_id is not null and reason is not null and version is not null
                and sign_up_max_total is not null and sign_up_max_per_day is not null, false));

-- The switch as the operator sees it; no row reads as shut at version 0.
-- lint: audit-deferred read-or-trigger evidgate.sign_up_switch_read_operator
create or replace function evidgate.sign_up_switch_read_operator(p_token_hashes bytea[])
returns table (
  outcome text, is_open boolean, max_total integer, max_per_day integer, reason text, set_by uuid,
  at timestamptz, version integer)
language plpgsql
volatile
security definer
set search_path = ''
as $$
begin
  if evidgate.operator_session_holder(p_token_hashes) is null then
    return query select 'unauthenticated'::text, null::boolean, null::integer, null::integer, null::text,
                        null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  return query
    select 'ok'::text, coalesce(s.is_open, false), coalesce(s.max_total, 0), coalesce(s.max_per_day, 0),
           s.reason, s.set_by, s.updated_at, coalesce(s.version, 0)
      from (select 1) one
      left join public.sign_up_switch s on s.scope = 'platform';
end
$$;

-- Opens or shuts sign-up, sets both ceilings, and records who did it and why, in one transaction.
create or replace function evidgate.sign_up_switch_set_operator(
  p_token_hashes bytea[],
  p_open boolean,
  p_max_total integer,
  p_max_per_day integer,
  p_reason text,
  p_expected_version integer,
  p_request_id text)
returns table (
  outcome text, is_open boolean, max_total integer, max_per_day integer, reason text, set_by uuid,
  at timestamptz, version integer)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '5000'
as $$
declare
  v_operator uuid;
  v_row public.sign_up_switch%rowtype;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'the sign-up switch is not set inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::boolean, null::integer, null::integer, null::text,
                        null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::boolean, null::integer, null::integer, null::text,
                        null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  perform pg_catalog.pg_advisory_xact_lock(7427, pg_catalog.hashtext('platform'));

  select s.* into v_row from public.sign_up_switch s where s.scope = 'platform';
  if p_expected_version is distinct from coalesce(v_row.version, 0) then
    return query select 'stale'::text, null::boolean, null::integer, null::integer, null::text, null::uuid,
                        null::timestamptz, null::integer;
    return;
  end if;

  insert into public.sign_up_switch as s (scope, is_open, max_total, max_per_day, reason, set_by)
  values ('platform', p_open, p_max_total, p_max_per_day, p_reason, v_operator)
  on conflict (scope) do update
    set is_open = excluded.is_open, max_total = excluded.max_total, max_per_day = excluded.max_per_day,
        reason = excluded.reason, set_by = excluded.set_by
  returning s.* into v_row;

  insert into public.platform_operator_audit
    (actor, action, operator_id, reason, version, request_id, sign_up_max_total, sign_up_max_per_day)
  values (v_operator, case when p_open then 'sign_up.open' else 'sign_up.close' end,
          v_operator, p_reason, v_row.version,
          case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end,
          v_row.max_total, v_row.max_per_day);

  return query select 'set'::text, v_row.is_open, v_row.max_total, v_row.max_per_day, v_row.reason, v_row.set_by,
                      v_row.updated_at, v_row.version;
end
$$;

revoke all on function evidgate.sign_up_switch_read_operator(bytea[])
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.sign_up_switch_read_operator(bytea[]) to evidgate_operator_auth;
revoke all on function evidgate.sign_up_switch_set_operator(bytea[], boolean, integer, integer, text, integer, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.sign_up_switch_set_operator(bytea[], boolean, integer, integer, text, integer, text)
  to evidgate_operator_auth;

-- The directory of 0182 with one more fact: whether a person made the workspace by signing up.
drop function if exists evidgate.operator_organization_directory(bytea[], uuid, integer, text);
create function evidgate.operator_organization_directory(
  p_token_hashes bytea[], p_after uuid, p_limit integer, p_request_id text)
returns table (outcome text, organization_id uuid, lifecycle_status text, self_signed_up boolean)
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
    return query select 'unauthenticated'::text, null::uuid, null::text, null::boolean;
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
    select 'listed'::text, listed.id, listed.status,
           exists (select 1 from public.self_signup s where s.org_id = listed.id)
      from (select pg_catalog.unnest(v_ids) as id, pg_catalog.unnest(v_statuses) as status) as listed
     order by listed.id;
end
$$;
revoke all on function evidgate.operator_organization_directory(bytea[], uuid, integer, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.operator_organization_directory(bytea[], uuid, integer, text) to evidgate_operator;
