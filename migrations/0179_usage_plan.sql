-- 0179_usage_plan.sql
--
-- A platform plan states two monthly ceilings: metered test results and AI credit. A published revision is
-- immutable; an organization is bound to one exact revision by an append-only assignment that a staff
-- operator writes under a support grant naming billing:write. No plan is seeded, and an organization without
-- an assignment keeps the behaviour it had.
--
-- THE CEILING IS NEVER COPIED INTO A COUNTER. quota_counter.quota_limit stays the operator cap and becomes
-- nullable: a planned organization's tenant counter may exist with no operator cap. The gate takes the
-- stricter of the counter's cap and the current assignment's ceiling inside its own statement, and the AI
-- credit trigger does the same for a new hold.
--
-- ONE REVISION PER REQUEST. The gate takes the shared form of the advisory lock ('usage_plan', org) before it
-- reads the assignment and keeps it to commit; an assignment takes the exclusive form, so no admission is
-- judged under two revisions and the first assignment's seeding sees every admission that already passed.
--
-- WHAT EACH ROLE GAINS. evidgate_operator_auth: EXECUTE on the five evidgate.usage_plan_* functions, which
-- derive the operator from a live session, never from an argument. evidgate_app: SELECT on its own tenant's
-- assignments. No runtime role holds a privilege on the plan catalogue. No policy changes for any grant.
--
-- LOCKS. `alter table public.quota_counter` takes ACCESS EXCLUSIVE for a catalogue change only. `alter table
-- public.platform_operator_audit` takes ACCESS EXCLUSIVE for a catalogue change, one CHECK scan, one foreign
-- key validation and one index build over a table that holds one row per operator act.
--
-- ROLLBACK (application first): drop the five functions and the two tables with their guard functions, the
-- platform_operator_audit plan constraints, index and column; restore 0158's support_grant_file and
-- operator_grant_ok, 0147's ai_credit_entry_spend and 0079's usage_quota_counter_guard; delete counters whose
-- quota_limit is null before restoring NOT NULL; remove the contracts/rls-exceptions.txt line.
set local lock_timeout = '5s';

-- lint: audit-deferred read-or-trigger evidgate.usage_plan_list, evidgate.usage_plan_history, evidgate.operator_grant_ok

create table if not exists public.usage_plan_revision (
  id uuid not null,
  code text not null,
  seq bigint not null,
  label text not null,
  results_limit bigint not null,
  ai_credit_limit_micro bigint not null,
  actor_id uuid not null,
  request_id text,
  created_at timestamptz not null default now(),
  constraint usage_plan_revision_pkey primary key (id),
  constraint usage_plan_revision_code_seq_key unique (code, seq),
  -- The target of the assignment's foreign key: a copied ceiling cannot differ from its revision.
  constraint usage_plan_revision_limits_key unique (id, results_limit, ai_credit_limit_micro),
  constraint usage_plan_revision_code_check check (code ~ '^[a-z][a-z0-9-]{0,62}$'),
  constraint usage_plan_revision_seq_check check (seq >= 1),
  constraint usage_plan_revision_label_check check (char_length(label) between 1 and 120),
  constraint usage_plan_revision_results_check check (results_limit between 0 and 1000000000000000),
  constraint usage_plan_revision_ai_check check (ai_credit_limit_micro between 0 and 1000000000000000),
  constraint usage_plan_revision_request_check check (char_length(request_id) <= 128)
);

create table if not exists public.usage_plan_assignment (
  id uuid not null,
  org_id uuid not null,
  seq bigint not null,
  plan_revision_id uuid not null,
  results_limit bigint not null,
  ai_credit_limit_micro bigint not null,
  grant_id uuid not null,
  operator_id uuid not null,
  request_key text not null,
  request_hash bytea not null,
  request_id text,
  effective_at timestamptz not null default now(),
  constraint usage_plan_assignment_pkey primary key (id),
  constraint usage_plan_assignment_org_id_key unique (org_id, id),
  -- The gate's one indexed read: the highest seq of one org.
  constraint usage_plan_assignment_org_seq_key unique (org_id, seq),
  constraint usage_plan_assignment_request_key unique (org_id, request_key),
  constraint usage_plan_assignment_org_fk foreign key (org_id) references public.organization (id),
  constraint usage_plan_assignment_grant_fk foreign key (org_id, grant_id)
    references public.support_grant (org_id, id),
  constraint usage_plan_assignment_revision_fk foreign key (plan_revision_id, results_limit, ai_credit_limit_micro)
    references public.usage_plan_revision (id, results_limit, ai_credit_limit_micro),
  constraint usage_plan_assignment_seq_check check (seq >= 1),
  constraint usage_plan_assignment_key_check check (char_length(request_key) between 1 and 128),
  constraint usage_plan_assignment_hash_check check (octet_length(request_hash) = 32)
);

create or replace function evidgate.usage_plan_revision_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    raise exception 'usage_plan_revision is append-only' using errcode = '23514';
  end
  $$;

-- History is never rewritten and never overtaken from below: a new row is always the org's current one.
create or replace function evidgate.usage_plan_assignment_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if exists (select 1 from public.usage_plan_assignment a where a.org_id = new.org_id and a.seq >= new.seq) then
        raise exception 'a plan assignment must follow the current one' using errcode = '23514';
      end if;
      return new;
    end if;
    -- DELETE is the owner's erasure path only.
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception 'usage_plan_assignment is append-only' using errcode = '23514';
  end
  $$;

revoke all on function evidgate.usage_plan_revision_guard(), evidgate.usage_plan_assignment_guard() from public;

drop trigger if exists usage_plan_revision_append_only on public.usage_plan_revision;
create trigger usage_plan_revision_append_only
  before update or delete on public.usage_plan_revision
  for each row execute function evidgate.usage_plan_revision_guard();

drop trigger if exists usage_plan_assignment_guard on public.usage_plan_assignment;
create trigger usage_plan_assignment_guard
  before insert or update or delete on public.usage_plan_assignment
  for each row execute function evidgate.usage_plan_assignment_guard();

alter table public.usage_plan_revision enable row level security;
alter table public.usage_plan_revision force row level security;
alter table public.usage_plan_assignment enable row level security;
alter table public.usage_plan_assignment force row level security;

drop policy if exists usage_plan_revision_owner on public.usage_plan_revision;
create policy usage_plan_revision_owner on public.usage_plan_revision
  to evidgate_owner using (true) with check (true);
drop policy if exists usage_plan_assignment_app_tenant on public.usage_plan_assignment;
create policy usage_plan_assignment_app_tenant on public.usage_plan_assignment
  for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists usage_plan_assignment_owner_backfill on public.usage_plan_assignment;
create policy usage_plan_assignment_owner_backfill on public.usage_plan_assignment
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges hand the app and operator roles rights on every new table.
revoke all on public.usage_plan_revision, public.usage_plan_assignment
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant select on public.usage_plan_assignment to evidgate_app;

-- The gate's read of the ceiling. Volatile plpgsql takes a fresh snapshot for the read, after the lock is held.
create or replace function evidgate.usage_plan_results_limit(p_org_id uuid)
returns bigint
language plpgsql
volatile
security invoker
set search_path = ''
as $$
begin
  perform pg_catalog.pg_advisory_xact_lock_shared(
    pg_catalog.hashtext('usage_plan'), pg_catalog.hashtext(p_org_id::text));
  return (
    select a.results_limit
      from public.usage_plan_assignment a
     where a.org_id = p_org_id
     order by a.seq desc
     limit 1);
end
$$;

-- The AI ceiling a tenant read shows. No lock: a shown figure admits nothing.
create or replace function evidgate.usage_plan_ai_credit_limit(p_org_id uuid)
returns bigint
language sql
stable
security invoker
set search_path = ''
as $$
  select a.ai_credit_limit_micro
    from public.usage_plan_assignment a
   where a.org_id = p_org_id
   order by a.seq desc
   limit 1
$$;

revoke all on function evidgate.usage_plan_results_limit(uuid), evidgate.usage_plan_ai_credit_limit(uuid)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.usage_plan_results_limit(uuid), evidgate.usage_plan_ai_credit_limit(uuid)
  to evidgate_app;

-- A planned organization's counter may carry no operator cap. A cap, once set, still only rises.
alter table public.quota_counter alter column quota_limit drop not null;

create or replace function evidgate.usage_quota_counter_guard() returns trigger
  language plpgsql
  security invoker
  set search_path = ''
  as $$
  begin
    if new.used < old.used then
      raise exception 'quota_counter used may not decrease (% -> %)', old.used, new.used
        using errcode = '23514';
    end if;

    if new.quota_limit < old.quota_limit or (old.quota_limit is not null and new.quota_limit is null) then
      raise exception 'quota_counter quota_limit may only move up (% -> %)', old.quota_limit, new.quota_limit
        using errcode = '23514';
    end if;

    -- The owner-run plan assignment raises the effective ceiling without touching the cap.
    if old.blocked_at is not null and new.blocked_at is null
       and coalesce(new.quota_limit <= old.quota_limit, new.quota_limit is null)
       and current_user <> 'evidgate_owner' then
      raise exception 'quota_counter blocked_at may only clear on a raise'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

alter table public.platform_operator_audit
  add column if not exists plan_revision_id uuid,
  drop constraint if exists platform_operator_audit_plan_publish_check,
  drop constraint if exists platform_operator_audit_plan_revision_fkey,
  add constraint platform_operator_audit_plan_publish_check
    check (action <> 'usage_plan.publish' or (plan_revision_id is not null and operator_id is not null)),
  add constraint platform_operator_audit_plan_revision_fkey
    foreign key (plan_revision_id) references public.usage_plan_revision (id);
create unique index if not exists platform_operator_audit_plan_publish_uq
  on public.platform_operator_audit (plan_revision_id) where action = 'usage_plan.publish';

-- A write needs a sign-in of the last 15 minutes. The expected revision is the newest of the code, or the
-- all-zero id for a code with none; the lock makes two publishes on one base answer one 'published'.
create or replace function evidgate.usage_plan_publish(
  p_token_hashes bytea[],
  p_code text,
  p_expected_revision uuid,
  p_revision_id uuid,
  p_label text,
  p_results_limit bigint,
  p_ai_credit_limit_micro bigint,
  p_request_id text)
returns table (outcome text, revision_id uuid, seq bigint, created_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_current uuid;
  v_seq bigint;
  v_request_id text := case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'plans are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::bigint, null::timestamptz;
    return;
  end if;
  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::uuid, null::bigint, null::timestamptz;
    return;
  end if;

  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('usage_plan_publish:' || p_code));

  select r.id, r.seq into v_current, v_seq
    from public.usage_plan_revision r
   where r.code = p_code
   order by r.seq desc
   limit 1;
  if p_expected_revision is null
     or coalesce(v_current, '00000000-0000-0000-0000-000000000000'::uuid) <> p_expected_revision then
    return query select 'stale'::text, v_current, v_seq, null::timestamptz;
    return;
  end if;

  v_seq := coalesce(v_seq, 0) + 1;
  insert into public.usage_plan_revision
    (id, code, seq, label, results_limit, ai_credit_limit_micro, actor_id, request_id)
  values
    (p_revision_id, p_code, v_seq, p_label, p_results_limit, p_ai_credit_limit_micro, v_operator, v_request_id);

  insert into public.platform_operator_audit (actor, action, operator_id, plan_revision_id, request_id)
  values (v_operator, 'usage_plan.publish', v_operator, p_revision_id, v_request_id);

  return query select 'published'::text, p_revision_id, v_seq, now();
end
$$;

-- The newest revision of every plan, in code order.
create or replace function evidgate.usage_plan_list(p_token_hashes bytea[], p_after_code text, p_limit integer)
returns table (
  revision_id uuid, code text, seq bigint, label text, results_limit bigint, ai_credit_limit_micro bigint,
  actor_id uuid, created_at timestamptz)
language sql
stable
security definer
set search_path = ''
as $$
  select distinct on (r.code)
         r.id, r.code, r.seq, r.label, r.results_limit, r.ai_credit_limit_micro, r.actor_id, r.created_at
    from public.usage_plan_revision r
   where evidgate.operator_session_holder(p_token_hashes) is not null
     and (p_after_code is null or r.code > p_after_code)
   order by r.code, r.seq desc
   limit least(greatest(p_limit, 1), 201)
$$;

create or replace function evidgate.usage_plan_history(
  p_token_hashes bytea[], p_code text, p_before_seq bigint, p_limit integer)
returns table (
  revision_id uuid, code text, seq bigint, label text, results_limit bigint, ai_credit_limit_micro bigint,
  actor_id uuid, created_at timestamptz)
language sql
stable
security definer
set search_path = ''
as $$
  select r.id, r.code, r.seq, r.label, r.results_limit, r.ai_credit_limit_micro, r.actor_id, r.created_at
    from public.usage_plan_revision r
   where evidgate.operator_session_holder(p_token_hashes) is not null
     and r.code = p_code
     and (p_before_seq is null or r.seq < p_before_seq)
   order by r.seq desc
   limit least(greatest(p_limit, 1), 201)
$$;

-- The live grant of this operator on this org that names billing:write by its full name; a read or wildcard
-- scope never counts.
create or replace function evidgate.usage_plan_grant(p_operator_id uuid, p_org_id uuid)
returns uuid
language sql
volatile
set search_path = ''
as $$
  select g.id
    from public.support_grant g
    join public.platform_operator o on o.id = g.operator_user_id and o.state = 'enabled'
    join public.organization org on org.id = g.org_id and org.status <> 'deleted'
   where g.operator_user_id = p_operator_id
     and g.org_id = p_org_id
     and g.approved_at is not null
     and g.revoked_at is null
     and g.expires_at > clock_timestamp()
     and 'billing:write' = any (g.scopes)
   order by g.expires_at desc, g.id
   limit 1
$$;

-- A refused use by the holder of an approved grant is told to the tenant, as a refused read under one is.
create or replace function evidgate.usage_plan_refused(p_operator_id uuid, p_org_id uuid, p_request_id text)
returns void
language sql
volatile
set search_path = ''
as $$
  select evidgate.support_access_refused(p_operator_id, g.id, p_request_id)
    from public.support_grant g
   where g.operator_user_id = p_operator_id and g.org_id = p_org_id and g.approved_at is not null
   order by g.expires_at desc, g.id
   limit 1
$$;

-- What the gate has admitted this UTC month: what the ledger holds, plus the accepted batches no ledger row
-- meters yet.
create or replace function evidgate.usage_plan_results_usage(p_org_id uuid)
returns numeric
language sql
stable
set search_path = ''
as $$
  select greatest(
    coalesce((select sum(l.quantity)
                from public.usage_ledger_entry l
               where l.org_id = p_org_id
                 and l.metric = 'results'
                 and l.period = to_char(now() at time zone 'UTC', 'YYYY-MM')
                 -- A row moved here from a billed month was admitted then; a correction was never admitted.
                 and l.original_period is null
                 and l.adjustment_of is null), 0)
    + coalesce((select sum(b.accepted)
                  from public.event_batch b
                 where b.org_id = p_org_id
                   and b.accepted > 0
                   and b.created_at >= date_trunc('month', now() at time zone 'UTC') at time zone 'UTC'
                   and b.created_at
                       < (date_trunc('month', now() at time zone 'UTC') + interval '1 month') at time zone 'UTC'
                   and not exists (
                     select 1
                       from public.usage_ledger_entry l
                      where l.org_id = b.org_id
                        and l.billing_key = 'batch:' || b.id::text || ':results')), 0),
    0)
$$;

-- Replaces an organization's plan. Every refusal returns before the first write. The order of the two locks,
-- the plan lock then the audit chain's, is the order an admission takes them in.
create or replace function evidgate.usage_plan_assign(
  p_token_hashes bytea[],
  p_org_id uuid,
  p_expected_assignment uuid,
  p_assignment_id uuid,
  p_plan_revision_id uuid,
  p_request_key text,
  p_request_hash bytea,
  p_request_id text,
  p_trace_id text)
returns table (
  outcome text, assignment_id uuid, seq bigint, plan_revision_id uuid, results_limit bigint,
  ai_credit_limit_micro bigint, effective_at timestamptz, grant_id uuid, previous_plan_revision_id uuid)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_grant uuid;
  v_existing public.usage_plan_assignment;
  v_current public.usage_plan_assignment;
  v_revision public.usage_plan_revision;
  v_period text := to_char(now() at time zone 'UTC', 'YYYY-MM');
  v_counter_used numeric;
  v_usage numeric;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'plan assignments are not written inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::bigint, null::uuid, null::bigint,
      null::bigint, null::timestamptz, null::uuid, null::uuid;
    return;
  end if;
  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::uuid, null::bigint, null::uuid, null::bigint,
      null::bigint, null::timestamptz, null::uuid, null::uuid;
    return;
  end if;
  if evidgate.usage_plan_grant(v_operator, p_org_id) is null then
    perform evidgate.usage_plan_refused(v_operator, p_org_id, p_request_id);
    return query select 'grant_required'::text, null::uuid, null::bigint, null::uuid, null::bigint,
      null::bigint, null::timestamptz, null::uuid, null::uuid;
    return;
  end if;

  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('usage_plan'), pg_catalog.hashtext(p_org_id::text));
  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('audit:' || p_org_id::text));
  -- The check that counts: a revoke that held the audit chain has committed and is seen here.
  v_grant := evidgate.usage_plan_grant(v_operator, p_org_id);
  if v_grant is null then
    perform evidgate.usage_plan_refused(v_operator, p_org_id, p_request_id);
    return query select 'grant_required'::text, null::uuid, null::bigint, null::uuid, null::bigint,
      null::bigint, null::timestamptz, null::uuid, null::uuid;
    return;
  end if;

  select a.* into v_existing
    from public.usage_plan_assignment a
   where a.org_id = p_org_id and a.request_key = p_request_key;
  if v_existing.id is not null then
    if v_existing.request_hash = p_request_hash then
      return query select 'replayed'::text, v_existing.id, v_existing.seq, v_existing.plan_revision_id,
        v_existing.results_limit, v_existing.ai_credit_limit_micro, v_existing.effective_at, v_existing.grant_id,
        (select a.plan_revision_id from public.usage_plan_assignment a
          where a.org_id = p_org_id and a.seq = v_existing.seq - 1);
    else
      return query select 'key_conflict'::text, null::uuid, null::bigint, null::uuid, null::bigint,
        null::bigint, null::timestamptz, null::uuid, null::uuid;
    end if;
    return;
  end if;

  select a.* into v_current
    from public.usage_plan_assignment a
   where a.org_id = p_org_id
   order by a.seq desc
   limit 1;
  if p_expected_assignment is null
     or coalesce(v_current.id, '00000000-0000-0000-0000-000000000000'::uuid) <> p_expected_assignment then
    return query select 'stale'::text, v_current.id, v_current.seq, v_current.plan_revision_id,
      v_current.results_limit, v_current.ai_credit_limit_micro, v_current.effective_at, v_current.grant_id, null::uuid;
    return;
  end if;

  select r.* into v_revision from public.usage_plan_revision r where r.id = p_plan_revision_id;
  if v_revision.id is null then
    return query select 'unknown_revision'::text, null::uuid, null::bigint, null::uuid, null::bigint,
      null::bigint, null::timestamptz, null::uuid, null::uuid;
    return;
  end if;

  if v_current.id is null then
    -- First assignment: the tenant counter of this month starts at what was really used.
    v_usage := evidgate.usage_plan_results_usage(p_org_id);
    select c.used into v_counter_used
      from public.quota_counter c
     where c.org_id = p_org_id and c.project_id is null and c.period = v_period and c.metric = 'results'
       for update;
    if v_counter_used > v_usage then
      return query select 'unreconciled'::text, null::uuid, null::bigint, null::uuid, null::bigint,
        null::bigint, null::timestamptz, null::uuid, null::uuid;
      return;
    end if;

    -- A month with no counter yet carries the operator cap of the newest earlier one.
    insert into public.quota_counter as c (id, org_id, project_id, period, metric, used, quota_limit, warn_ratio)
    select pg_catalog.uuidv7(), p_org_id, null, v_period, 'results', v_usage, prior.quota_limit,
           coalesce(prior.warn_ratio, 0.8)
      from (select 1) as one
      left join lateral (
        select q.quota_limit, q.warn_ratio
          from public.quota_counter q
         where q.org_id = p_org_id and q.project_id is null and q.metric = 'results' and q.period < v_period
         order by q.period desc
         limit 1) as prior on true
    on conflict (org_id, (coalesce(project_id, '00000000-0000-0000-0000-000000000000'::uuid)), period, metric)
    do update set used = excluded.used;
  end if;

  -- A refusal stamp describes the old ceiling: it goes when the effective one rises and leaves room.
  update public.quota_counter c
     set blocked_at = null
   where c.org_id = p_org_id and c.project_id is null and c.period = v_period and c.metric = 'results'
     and c.blocked_at is not null
     and c.used < least(c.quota_limit, v_revision.results_limit)
     and least(c.quota_limit, v_revision.results_limit) > least(c.quota_limit, v_current.results_limit);

  insert into public.usage_plan_assignment
    (id, org_id, seq, plan_revision_id, results_limit, ai_credit_limit_micro, grant_id, operator_id,
     request_key, request_hash, request_id)
  values
    (p_assignment_id, p_org_id, coalesce(v_current.seq, 0) + 1, v_revision.id, v_revision.results_limit,
     v_revision.ai_credit_limit_micro, v_grant, v_operator, p_request_key, p_request_hash,
     case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end);

  perform evidgate.audit_append_event(
    'platform_operator', 'plan.assign', p_org_id, v_operator, 'plan_assignment', p_assignment_id::text,
    pg_catalog.jsonb_strip_nulls(pg_catalog.jsonb_build_object(
      'support_grant_id', v_grant::text,
      'plan_revision_id', v_revision.id::text,
      'previous_plan_revision_id', v_current.plan_revision_id::text,
      'results_limit', v_revision.results_limit::text,
      'ai_credit_limit_micro', v_revision.ai_credit_limit_micro::text)),
    p_request_id, p_trace_id, null);
  perform evidgate.support_access_event(p_org_id, null, v_operator, v_grant, 'plan_assigned', false, p_request_id);

  return query
    select 'assigned'::text, a.id, a.seq, a.plan_revision_id, a.results_limit, a.ai_credit_limit_micro,
           a.effective_at, a.grant_id, v_current.plan_revision_id
      from public.usage_plan_assignment a
     where a.id = p_assignment_id;
end
$$;

-- The current assignment with this month's usage, under the same grant and sign-in as a write, and audited.
create or replace function evidgate.usage_plan_assignment_view(
  p_token_hashes bytea[], p_org_id uuid, p_request_id text, p_trace_id text)
returns table (
  outcome text, assignment_id uuid, seq bigint, plan_revision_id uuid, plan_code text, plan_seq bigint,
  label text, results_limit bigint, ai_credit_limit_micro bigint, effective_at timestamptz, period text,
  results_used numeric, results_cap numeric, ai_credit_spent_micro bigint, ai_credit_cap_micro bigint,
  grant_id uuid)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_grant uuid;
  v_current public.usage_plan_assignment;
  v_period text := to_char(now() at time zone 'UTC', 'YYYY-MM');
begin
  if evidgate.current_org_id() is not null then
    raise exception 'plan assignments are not read inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::bigint, null::uuid, null::text, null::bigint,
      null::text, null::bigint, null::bigint, null::timestamptz, null::text, null::numeric, null::numeric,
      null::bigint, null::bigint, null::uuid;
    return;
  end if;
  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::uuid, null::bigint, null::uuid, null::text, null::bigint,
      null::text, null::bigint, null::bigint, null::timestamptz, null::text, null::numeric, null::numeric,
      null::bigint, null::bigint, null::uuid;
    return;
  end if;
  if evidgate.usage_plan_grant(v_operator, p_org_id) is not null then
    perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('audit:' || p_org_id::text));
    v_grant := evidgate.usage_plan_grant(v_operator, p_org_id);
  end if;
  if v_grant is null then
    perform evidgate.usage_plan_refused(v_operator, p_org_id, p_request_id);
    return query select 'grant_required'::text, null::uuid, null::bigint, null::uuid, null::text, null::bigint,
      null::text, null::bigint, null::bigint, null::timestamptz, null::text, null::numeric, null::numeric,
      null::bigint, null::bigint, null::uuid;
    return;
  end if;

  select a.* into v_current
    from public.usage_plan_assignment a
   where a.org_id = p_org_id
   order by a.seq desc
   limit 1;

  perform evidgate.audit_append_event(
    'platform_operator', 'plan.assignment_read', p_org_id, v_operator, 'plan_assignment',
    coalesce(v_current.id, p_org_id)::text,
    pg_catalog.jsonb_build_object('support_grant_id', v_grant::text), p_request_id, p_trace_id, null);
  perform evidgate.support_access_event(p_org_id, null, v_operator, v_grant, 'read', false, p_request_id);

  return query
    select case when v_current.id is null then 'unassigned' else 'assigned' end,
           v_current.id, v_current.seq, v_current.plan_revision_id, r.code, r.seq, r.label,
           v_current.results_limit, v_current.ai_credit_limit_micro, v_current.effective_at, v_period,
           coalesce(c.used, evidgate.usage_plan_results_usage(p_org_id)),
           c.quota_limit,
           coalesce(case when acc.period_start = date_trunc('month', now() at time zone 'UTC')::date
                         then acc.period_spent_micro end, 0),
           acc.period_cap_micro, v_grant
      from (select 1) as one
      left join public.usage_plan_revision r on r.id = v_current.plan_revision_id
      left join public.quota_counter c
        on c.org_id = p_org_id and c.project_id is null and c.period = v_period and c.metric = 'results'
      left join public.ai_credit_account acc on acc.org_id = p_org_id;
end
$$;

revoke all on function
  evidgate.usage_plan_publish(bytea[], text, uuid, uuid, text, bigint, bigint, text),
  evidgate.usage_plan_list(bytea[], text, integer),
  evidgate.usage_plan_history(bytea[], text, bigint, integer),
  evidgate.usage_plan_grant(uuid, uuid),
  evidgate.usage_plan_results_usage(uuid),
  evidgate.usage_plan_refused(uuid, uuid, text),
  evidgate.usage_plan_assign(bytea[], uuid, uuid, uuid, uuid, text, bytea, text, text),
  evidgate.usage_plan_assignment_view(bytea[], uuid, text, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- One statement per function: scripts/check-rls.py judges each grant's recipients.
grant execute on function evidgate.usage_plan_publish(bytea[], text, uuid, uuid, text, bigint, bigint, text)
  to evidgate_operator_auth;
grant execute on function evidgate.usage_plan_list(bytea[], text, integer) to evidgate_operator_auth;
grant execute on function evidgate.usage_plan_history(bytea[], text, bigint, integer) to evidgate_operator_auth;
grant execute on function evidgate.usage_plan_assign(bytea[], uuid, uuid, uuid, uuid, text, bytea, text, text)
  to evidgate_operator_auth;
grant execute on function evidgate.usage_plan_assignment_view(bytea[], uuid, text, text) to evidgate_operator_auth;

-- A support request may name read scopes and billing:write, the one write a grant can carry. It opens no row
-- policy: only the plan functions above look for it.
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
     or p_project_ids is null or cardinality(p_project_ids) not between 1 and 100 then
    raise exception 'a support request names read scopes or billing:write, and 1 to 100 projects'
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

  return query
    select 'filed'::text, g.id, g.created_at, g.expires_at
      from public.support_grant g
     where g.id = v_id;
end
$$;

-- billing:write is read by the plan functions only: it never satisfies a row policy.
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
          where s.scope <> 'billing:write'
            and (pg_catalog.split_part(s.scope, ':', 2) = '*'
                 or (pg_catalog.split_part(s.scope, ':', 2) = 'read') = (p_action = 'read'))))
$$;

-- A new hold also fits the assigned plan's monthly ceiling; settle and refund never ask it.
create or replace function evidgate.ai_credit_entry_spend() returns trigger
  language plpgsql
  security definer
  set search_path = ''
  as $$
  declare
    v_day date;
    v_month date;
    v_cap bigint;
    v_spent bigint;
    v_unused bigint;
    v_delta bigint;
    v_reserved_at timestamptz;
    v_plan_limit bigint;
  begin
    -- A definer body: refuse to run for any table but the one it keeps the counters of.
    if tg_relid <> 'public.ai_credit_entry'::regclass then
      raise exception 'ai_credit_entry_spend: attached to the wrong table' using errcode = '42501';
    end if;
    v_cap := nullif(current_setting('evidgate.ai_spend_cap_micro', true), '')::bigint;

    if new.kind = 'reserve' then
      v_day := (new.created_at at time zone 'utc')::date;
      v_month := date_trunc('month', new.created_at at time zone 'utc')::date;

      insert into public.ai_credit_open_reserve (id, org_id, project_id, call_id, amount_micro, reserved_at)
      values (new.id, new.org_id, new.project_id, new.call_id, new.amount_micro, new.created_at);

      -- The assigned plan's ceiling is one more bound of this statement, so one revision judges the hold.
      select p.ai_credit_limit_micro into v_plan_limit
        from public.usage_plan_assignment p
       where p.org_id = new.org_id
       order by p.seq desc
       limit 1;

      update public.ai_credit_account a
         set period_start = v_month,
             period_spent_micro =
               case when a.period_start = v_month then a.period_spent_micro else 0 end + new.amount_micro
       where a.org_id = new.org_id and a.id = new.account_id
         and coalesce(
               case when a.period_start = v_month then a.period_spent_micro else 0 end
                 <= least(a.period_cap_micro, v_plan_limit) - new.amount_micro,
               true);
      if not found then
        raise exception 'ai_credit_entry_spend: the hold does not fit the tenant ceiling' using errcode = 'EG002';
      end if;

      insert into public.ai_spend_global as g (day, spent_micro)
      select v_day, new.amount_micro where v_cap is null or new.amount_micro <= v_cap
      on conflict (day) do update
        set spent_micro = g.spent_micro + excluded.spent_micro
        where v_cap is null or g.spent_micro <= v_cap - excluded.spent_micro
      returning g.spent_micro into v_spent;
      if v_spent is null then
        raise exception 'ai_credit_entry_spend: the hold does not fit the daily ceiling' using errcode = 'EG001';
      end if;
    elsif new.kind in ('consume', 'refund') then
      delete from public.ai_credit_open_reserve r
       where r.org_id = new.org_id and r.call_id = new.call_id
      returning r.reserved_at into v_reserved_at;

      if v_reserved_at is not null then
        v_unused := new.released_micro - case when new.kind = 'consume' then new.amount_micro else 0 end;
        if v_unused > 0 then
          update public.ai_credit_account
             set period_spent_micro = greatest(period_spent_micro - v_unused, 0)
           where org_id = new.org_id and id = new.account_id
             and period_start = date_trunc('month', v_reserved_at at time zone 'utc')::date;
        end if;

        v_delta := coalesce(new.platform_micro, case when new.kind = 'consume' then new.amount_micro else 0 end)
                   - new.released_micro;
        if v_delta <> 0 then
          v_day := (v_reserved_at at time zone 'utc')::date;
          update public.ai_spend_global
             set spent_micro =
                   case when v_delta > 0 and spent_micro > 9223372036854775807 - v_delta then 9223372036854775807
                        else greatest(spent_micro + v_delta, 0) end
           where day = v_day
          returning spent_micro into v_spent;
          -- Only a cost above the hold can newly reach the alert line here.
          if v_delta < 0 then
            v_spent := null;
          end if;
        end if;
      end if;
    end if;

    if v_cap is not null and v_spent is not null then
      update public.ai_spend_global
         set alerted_at = now()
       where day = v_day and alerted_at is null and spent_micro >= v_cap - v_cap / 5;
      if found then
        perform set_config('evidgate.ai_spend_alert', v_day::text || ' ' || v_spent::text, true);
      end if;
    end if;

    return null;
  end
  $$;
