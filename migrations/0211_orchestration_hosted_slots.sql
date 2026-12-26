-- 0211_orchestration_hosted_slots.sql
-- Why: one customer must not hold every hosted runner, customers must take fair turns, and Evidgate needs one stop
--   that ends everything hosted without a restart.
-- What: public.hosted_execution_switch (one platform row, no org_id), evidgate_resolve.hosted_execution_open (the
--   one reader), two operator functions that read and set it, and evidgate_resolve.next_hosted_jobs with the
--   per-organization cap, the turn order and a usable hosted worker required. The two-argument function of 0209
--   and its index are dropped.
-- Guards: no row means stopped. Every reader holds a shared advisory lock (class 7426) to the end of its
--   transaction and the writer takes it exclusively, so a job start and a stop never pass each other. The
--   candidate function answers ids only, and nothing to an unknown, revoked or expired worker.
--
--   | Role                   | Object                                                  | Privileges |
--   | ---------------------- | ------------------------------------------------------- | ---------- |
--   | evidgate_app           | evidgate_resolve.hosted_execution_open, next_hosted_jobs | EXECUTE   |
--   | evidgate_operator_auth | evidgate.hosted_execution_switch_{read,set}_operator    | EXECUTE    |
--   | every runtime role     | public.hosted_execution_switch                          | none       |
--
-- Lock: one new table; ACCESS EXCLUSIVE on platform_operator_audit (two checks, one scan) and, for the dropped
--   index, on job; SHARE on job and job_lease while the new indexes are built; lock_timeout 5 s stops a deploy
--   that queues behind a writer.
-- Rollback: stop hosted admission and roll the API back. The table and functions may stay. The previous build
--   calls the two-argument function dropped here, so its hosted claim fails and hands out nothing.
set local lock_timeout = '5s';

create table if not exists public.hosted_execution_switch (
  scope text not null,
  is_open boolean not null,
  reason text not null,
  set_by uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint hosted_execution_switch_pkey primary key (scope),
  constraint hosted_execution_switch_scope_check check (scope = 'platform'),
  constraint hosted_execution_switch_reason_check
    check (char_length(reason) between 1 and 500 and btrim(reason) <> ''),
  constraint hosted_execution_switch_set_by_fk foreign key (set_by) references public.platform_operator (id),
  constraint hosted_execution_switch_version_check check (version >= 1)
);

drop trigger if exists hosted_execution_switch_set_updated_at_and_version on public.hosted_execution_switch;
create trigger hosted_execution_switch_set_updated_at_and_version
  before update on public.hosted_execution_switch
  for each row execute function public.set_updated_at_and_version();

alter table public.hosted_execution_switch enable row level security;
alter table public.hosted_execution_switch force row level security;

drop policy if exists hosted_execution_switch_owner on public.hosted_execution_switch;
create policy hosted_execution_switch_owner on public.hosted_execution_switch
  for all to evidgate_owner using (true) with check (true);

revoke all on public.hosted_execution_switch
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

alter table public.platform_operator_audit
  drop constraint if exists platform_operator_audit_reason_check,
  add constraint platform_operator_audit_reason_check check (
    reason is null
    or reason in ('disabled', 'tenant_mismatch')
    or (action = 'service_identity.revoke_all' and char_length(reason) between 1 and 500)
    or (action in ('hosted_execution.stop', 'hosted_execution.open') and char_length(reason) between 1 and 500)),
  drop constraint if exists platform_operator_audit_hosted_execution_check,
  add constraint platform_operator_audit_hosted_execution_check check (
    action not like 'hosted\_execution.%'
    or coalesce(operator_id is not null and reason is not null and version is not null, false));

-- The queue by organization, the order each organization's jobs start in.
create index if not exists job_hosted_queue_idx
  on public.job (org_id, created_at, id) where executor = 'hosted' and state = 'queued';
-- When an organization's last hosted job started.
create index if not exists job_lease_hosted_started_idx
  on public.job_lease (org_id, leased_at) where hosted_worker_id is not null;
drop index if exists public.job_hosted_next_idx;

-- The one reader of the switch. Volatile, so the read after the lock sees what a writer committed while it waited.
-- lint: audit-deferred read-or-trigger evidgate_resolve.hosted_execution_open
create or replace function evidgate_resolve.hosted_execution_open()
  returns boolean
  language plpgsql
  volatile
  security definer
  set search_path = ''
  as $$
  begin
    perform pg_catalog.pg_advisory_xact_lock_shared(7426, pg_catalog.hashtext('platform'));
    return coalesce((select s.is_open from public.hosted_execution_switch s where s.scope = 'platform'), false);
  end
  $$;

revoke all on function evidgate_resolve.hosted_execution_open() from public;
grant execute on function evidgate_resolve.hosted_execution_open() to evidgate_app;

drop function if exists evidgate_resolve.next_hosted_jobs(uuid, text);

-- Which jobs a worker may try next, as ids only. The answer is advice: the claim decides again inside the
-- organization's transaction. Turns: an organization's n-th waiting job counts as its (live + n)-th; ties go to
-- the organization whose last hosted job started longest ago, then to the oldest job.
-- lint: audit-deferred bearer-handler evidgate_resolve.next_hosted_jobs
create or replace function evidgate_resolve.next_hosted_jobs(p_worker uuid, p_claim_key text, p_cap integer)
  returns table (org_id uuid, job_id uuid)
  language sql volatile
  security definer
  set search_path = ''
  as $$
    with recursive waiting as (
      -- One index probe for each organization with a queued job, however long its queue is.
      (select j.org_id
         from public.job j
        where j.executor = 'hosted' and j.state = 'queued'
        order by j.org_id
        limit 1)
      union all
      select n.org_id
        from waiting w
       cross join lateral (
         select j.org_id
           from public.job j
          where j.executor = 'hosted' and j.state = 'queued' and j.org_id > w.org_id
          order by j.org_id
          limit 1) n
    ),
    eligible as (
      select w.org_id, held.live,
             (select max(l.leased_at)
                from public.job_lease l
               where l.org_id = w.org_id and l.hosted_worker_id is not null) as last_started
        from waiting w
       cross join lateral (
         select count(*)::integer as live
           from public.job h
          where h.org_id = w.org_id and h.executor = 'hosted' and h.state in ('leased', 'running')) held
       where held.live < p_cap
         -- Before the limit, so a suspended organization's jobs cannot crowd others out. Not `exists`: with no
         -- statistics on the small organization table it is guessed to match nothing.
         and coalesce((select o.status = 'active' from public.organization o where o.id = w.org_id), false)
    )
    select c.org_id, c.job_id
      from (
        select l.org_id, l.job_id, 0 as rank, 0 as turn, l.leased_at as last_started, l.leased_at as created_at
          from public.job_lease l
         where l.hosted_worker_id = p_worker and l.claim_key = p_claim_key
           and l.outcome = 'active' and l.expires_at > now()
        union all
        select e.org_id, q.id, 1, e.live + q.position, e.last_started, q.created_at
          from eligible e
         cross join lateral (
           select oldest.id, oldest.created_at,
                  row_number() over (order by oldest.created_at, oldest.id)::integer as position
             from (
               select j.id, j.created_at
                 from public.job j
                 join public.run r on r.org_id = j.org_id and r.id = j.run_id
                where j.org_id = e.org_id and j.executor = 'hosted' and j.state = 'queued'
                  and (j.queue_timeout_at is null or j.queue_timeout_at > now())
                  and r.state not in ('complete', 'incomplete', 'canceled')
                order by j.created_at, j.id
                limit p_cap - e.live) oldest) q
      ) c
     where (select w.state = 'active' and w.expires_at > now() from public.hosted_worker w where w.id = p_worker)
       and (select evidgate_resolve.hosted_execution_open())
     order by c.rank, c.turn, c.last_started nulls first, c.created_at, c.job_id
     limit 5
  $$;

revoke all on function evidgate_resolve.next_hosted_jobs(uuid, text, integer) from public;
grant execute on function evidgate_resolve.next_hosted_jobs(uuid, text, integer) to evidgate_app;

-- The switch as the operator sees it; no row reads as stopped at version 0.
-- lint: audit-deferred read-or-trigger evidgate.hosted_execution_switch_read_operator
create or replace function evidgate.hosted_execution_switch_read_operator(p_token_hashes bytea[])
returns table (outcome text, is_open boolean, reason text, set_by uuid, at timestamptz, version integer)
language plpgsql
volatile
security definer
set search_path = ''
as $$
begin
  if evidgate.operator_session_holder(p_token_hashes) is null then
    return query select 'unauthenticated'::text, null::boolean, null::text, null::uuid, null::timestamptz,
                        null::integer;
    return;
  end if;

  return query
    select 'ok'::text, coalesce(s.is_open, false), s.reason, s.set_by, s.updated_at, coalesce(s.version, 0)
      from (select 1) one
      left join public.hosted_execution_switch s on s.scope = 'platform';
end
$$;

-- Stops or opens hosted execution and records who did it and why, in one transaction.
create or replace function evidgate.hosted_execution_switch_set_operator(
  p_token_hashes bytea[],
  p_open boolean,
  p_reason text,
  p_expected_version integer,
  p_request_id text)
returns table (outcome text, is_open boolean, reason text, set_by uuid, at timestamptz, version integer)
language plpgsql
volatile
security definer
set search_path = ''
-- Longer than the other operator writes: a stop waits for the claims already in flight.
set lock_timeout = '5000'
as $$
declare
  v_operator uuid;
  v_row public.hosted_execution_switch%rowtype;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'the hosted execution switch is not set inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::boolean, null::text, null::uuid, null::timestamptz,
                        null::integer;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::boolean, null::text, null::uuid, null::timestamptz,
                        null::integer;
    return;
  end if;

  perform pg_catalog.pg_advisory_xact_lock(7426, pg_catalog.hashtext('platform'));

  select s.* into v_row from public.hosted_execution_switch s where s.scope = 'platform';
  if p_expected_version is distinct from coalesce(v_row.version, 0) then
    return query select 'stale'::text, null::boolean, null::text, null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  insert into public.hosted_execution_switch as s (scope, is_open, reason, set_by)
  values ('platform', p_open, p_reason, v_operator)
  on conflict (scope) do update set is_open = excluded.is_open, reason = excluded.reason, set_by = excluded.set_by
  returning s.* into v_row;

  insert into public.platform_operator_audit (actor, action, operator_id, reason, version, request_id)
  values (v_operator, case when p_open then 'hosted_execution.open' else 'hosted_execution.stop' end,
          v_operator, p_reason, v_row.version,
          case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end);

  return query select 'set'::text, v_row.is_open, v_row.reason, v_row.set_by, v_row.updated_at, v_row.version;
end
$$;

revoke all on function evidgate.hosted_execution_switch_read_operator(bytea[])
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.hosted_execution_switch_read_operator(bytea[]) to evidgate_operator_auth;
revoke all on function evidgate.hosted_execution_switch_set_operator(bytea[], boolean, text, integer, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.hosted_execution_switch_set_operator(bytea[], boolean, text, integer, text)
  to evidgate_operator_auth;
