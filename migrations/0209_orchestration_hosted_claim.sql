-- 0209_orchestration_hosted_claim.sql
-- Why: a hosted run waits for Evidgate's own worker, which is not any tenant's agent. It needs an identity that
--   belongs to the platform, a lease that names it, and one way to learn which organization has the next job.
-- What: public.hosted_worker (the platform's workers) and public.hosted_worker_token_issue (spent assertion ids),
--   both without org_id. public.job_lease names a service identity or a hosted worker, exactly one, matching the
--   job's executor, and keeps the hosted worker's claim key. evidgate_resolve.resolve_hosted_worker and
--   evidgate_resolve.next_hosted_jobs; evidgate.spend_hosted_worker_assertion; three operator functions that create,
--   list and revoke workers and record the act in the platform trail.
-- Guards: a worker's key and lifetime never change and a revocation is final; a lease never changes its holder; a
--   hosted job is never leased by an agent identity nor an agent job by a worker.
--
--   | Role                   | Object                                               | Privileges                  |
--   | ---------------------- | ---------------------------------------------------- | --------------------------- |
--   | evidgate_app           | resolve_hosted_worker, next_hosted_jobs,             | EXECUTE                     |
--   |                        | spend_hosted_worker_assertion                        |                             |
--   | evidgate_app           | public.job_lease (hosted_worker_id, claim_key)       | INSERT                      |
--   | evidgate_operator_auth | hosted_worker_{create,list,revoke}_operator          | EXECUTE                     |
--   | every runtime role     | public.hosted_worker, public.hosted_worker_token_issue | none                      |
--
-- Lock: two new tables; ACCESS EXCLUSIVE on job_lease (columns, checks and one scan of its rows, the foreign key)
--   and platform_operator_audit (column, check, foreign key); SHARE on job while the claim index is built;
--   lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: stop hosted admission and roll the API back. The new columns, tables and functions may stay; the
--   previous build writes agent leases only, which the new checks accept.
set local lock_timeout = '5s';

create table if not exists public.hosted_worker (
  id uuid not null,
  name text not null,
  public_key bytea not null,
  state text not null default 'active',
  expires_at timestamptz not null,
  revoked_at timestamptz,
  created_by uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint hosted_worker_pkey primary key (id),
  constraint hosted_worker_created_by_fk foreign key (created_by) references public.platform_operator (id),
  constraint hosted_worker_name_length_check check (char_length(name) between 1 and 120),
  -- The DER SubjectPublicKeyInfo of an ECDSA P-256 key is always 91 bytes.
  constraint hosted_worker_public_key_check check (octet_length(public_key) = 91),
  constraint hosted_worker_state_check check (state in ('active', 'revoked')),
  constraint hosted_worker_revoked_check check ((state = 'revoked') = (revoked_at is not null)),
  constraint hosted_worker_expiry_check
    check (expires_at > created_at and expires_at <= created_at + interval '8760 hours'),
  constraint hosted_worker_version_check check (version >= 1)
);

create index if not exists hosted_worker_created_idx on public.hosted_worker (created_at, id);

create or replace function evidgate.hosted_worker_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.state <> 'active' then
        raise exception 'hosted_worker_state_invalid: a worker is inserted active' using errcode = '23514';
      end if;
      return new;
    end if;

    if old.state = 'revoked' then
      raise exception 'hosted_worker_revoked_final: a revocation is never undone or rewritten'
        using errcode = '23514';
    end if;

    if new.id is distinct from old.id
       or new.public_key is distinct from old.public_key
       or new.expires_at is distinct from old.expires_at
       or new.created_by is distinct from old.created_by
       or new.created_at is distinct from old.created_at then
      raise exception 'hosted_worker_immutable: the key and lifetime of a worker never change (UPDATE)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.hosted_worker_guard() from public;

drop trigger if exists hosted_worker_guard on public.hosted_worker;
create trigger hosted_worker_guard
  before insert or update on public.hosted_worker
  for each row execute function evidgate.hosted_worker_guard();

drop trigger if exists hosted_worker_set_updated_at_and_version on public.hosted_worker;
create trigger hosted_worker_set_updated_at_and_version
  before update on public.hosted_worker
  for each row execute function public.set_updated_at_and_version();

create table if not exists public.hosted_worker_token_issue (
  worker_id uuid not null,
  assertion_id text not null,
  expires_at timestamptz not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  -- One token for each assertion id of a worker, also when two requests arrive together.
  constraint hosted_worker_token_issue_pkey primary key (worker_id, assertion_id),
  constraint hosted_worker_token_issue_worker_fk foreign key (worker_id) references public.hosted_worker (id),
  constraint hosted_worker_token_issue_assertion_id_check check (char_length(assertion_id) between 1 and 128)
);

drop trigger if exists hosted_worker_token_issue_set_updated_at_and_version on public.hosted_worker_token_issue;
create trigger hosted_worker_token_issue_set_updated_at_and_version
  before update on public.hosted_worker_token_issue
  for each row execute function public.set_updated_at_and_version();

-- Platform tables: no runtime role holds a privilege, and only the owner of the functions below has a policy.
alter table public.hosted_worker enable row level security;
alter table public.hosted_worker force row level security;
alter table public.hosted_worker_token_issue enable row level security;
alter table public.hosted_worker_token_issue force row level security;

drop policy if exists hosted_worker_owner on public.hosted_worker;
create policy hosted_worker_owner on public.hosted_worker
  for all to evidgate_owner using (true) with check (true);

drop policy if exists hosted_worker_token_issue_owner on public.hosted_worker_token_issue;
create policy hosted_worker_token_issue_owner on public.hosted_worker_token_issue
  for all to evidgate_owner using (true) with check (true);

revoke all on public.hosted_worker, public.hosted_worker_token_issue
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- A lease is held by exactly one of the two kinds of holder.
alter table public.job_lease
  add column if not exists hosted_worker_id uuid,
  add column if not exists claim_key text,
  alter column service_identity_id drop not null,
  drop constraint if exists job_lease_holder_check,
  add constraint job_lease_holder_check check (num_nonnulls(service_identity_id, hosted_worker_id) = 1),
  drop constraint if exists job_lease_claim_key_check,
  add constraint job_lease_claim_key_check check (
    (hosted_worker_id is null) = (claim_key is null)
    and (claim_key is null or char_length(claim_key) between 1 and 128)),
  drop constraint if exists job_lease_hosted_worker_fk,
  add constraint job_lease_hosted_worker_fk foreign key (hosted_worker_id) references public.hosted_worker (id);

-- A claim whose answer was lost is sent again with its key and finds this one lease.
create unique index if not exists job_lease_hosted_claim_key
  on public.job_lease (hosted_worker_id, claim_key) where outcome = 'active';

grant insert (hosted_worker_id, claim_key) on public.job_lease to evidgate_app;

-- 0198's guard: the two new columns never change, and the holder's kind matches the job's executor.
create or replace function evidgate.job_lease_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.outcome <> 'active' then
        raise exception 'job_lease_state_invalid: a lease is inserted active' using errcode = '23514';
      end if;
      if exists (select 1
                   from public.job j
                  where j.org_id = new.org_id and j.id = new.job_id
                    and j.executor <> case when new.hosted_worker_id is null then 'agent' else 'hosted' end) then
        raise exception 'job_lease_holder_invalid: the holder cannot lease a job of this executor'
          using errcode = '23514';
      end if;
      return new;
    end if;

    if old.outcome <> 'active' then
      raise exception 'job_lease_final: an ended lease never changes' using errcode = '23514';
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.job_id is distinct from old.job_id
       or new.service_identity_id is distinct from old.service_identity_id
       or new.hosted_worker_id is distinct from old.hosted_worker_id
       or new.claim_key is distinct from old.claim_key
       or new.epoch is distinct from old.epoch
       or new.leased_at is distinct from old.leased_at
       or new.created_at is distinct from old.created_at then
      raise exception 'job_lease_immutable: who holds a lease never changes (UPDATE)' using errcode = '23514';
    end if;

    return new;
  end
  $$;

-- The next job across every organization, oldest first.
create index if not exists job_hosted_next_idx
  on public.job (created_at, id) where executor = 'hosted' and state = 'queued';

-- A worker has no organization, so these two lookups run before any tenant scope. They write nothing.
-- lint: audit-deferred bearer-handler evidgate_resolve.resolve_hosted_worker
create or replace function evidgate_resolve.resolve_hosted_worker(p_worker uuid)
  returns table (public_key bytea, usable boolean)
  language sql stable
  security definer
  set search_path = ''
  as $$
    select w.public_key, w.state = 'active' and w.expires_at > now()
      from public.hosted_worker w
     where w.id = p_worker
  $$;

revoke all on function evidgate_resolve.resolve_hosted_worker(uuid) from public;
grant execute on function evidgate_resolve.resolve_hosted_worker(uuid) to evidgate_app;

-- Ids only: the job this claim key already holds, then the oldest hosted jobs that can still start. The claim
-- locks and checks each one again inside its organization.
-- lint: audit-deferred bearer-handler evidgate_resolve.next_hosted_jobs
create or replace function evidgate_resolve.next_hosted_jobs(p_worker uuid, p_claim_key text)
  returns table (org_id uuid, job_id uuid)
  language sql stable
  security definer
  set search_path = ''
  as $$
    select w.org_id, w.job_id
      from (
        select l.org_id, l.job_id, 0 as rank, l.leased_at as at
          from public.job_lease l
         where l.hosted_worker_id = p_worker and l.claim_key = p_claim_key
           and l.outcome = 'active' and l.expires_at > now()
        union all
        (select j.org_id, j.id, 1, j.created_at
           from public.job j
           join public.run r on r.org_id = j.org_id and r.id = j.run_id
          where j.executor = 'hosted'
            and j.state = 'queued'
            and (j.queue_timeout_at is null or j.queue_timeout_at > now())
            and r.state not in ('complete', 'incomplete', 'canceled')
            -- Before the limit, so a suspended organization's jobs cannot crowd others out. Not `exists`: with no
            -- statistics on the small organization table it is guessed to match nothing and the queue gets sorted.
            and coalesce((select o.status = 'active' from public.organization o where o.id = j.org_id), false)
          order by j.created_at, j.id
          limit 5)
      ) w
     order by w.rank, w.at, w.job_id
     limit 5
  $$;

revoke all on function evidgate_resolve.next_hosted_jobs(uuid, text) from public;
grant execute on function evidgate_resolve.next_hosted_jobs(uuid, text) to evidgate_app;

-- Records one assertion id; false when it was spent before. Rows of this worker stay a day past the assertion's
-- expiry, far longer than it can still be presented.
-- lint: audit-deferred bearer-handler evidgate.spend_hosted_worker_assertion
create or replace function evidgate.spend_hosted_worker_assertion(
  p_worker uuid, p_assertion_id text, p_expires_at timestamptz)
  returns boolean
  language plpgsql
  volatile
  security definer
  set search_path = ''
  set lock_timeout = '2000'
  as $$
  declare
    v_count integer;
  begin
    delete from public.hosted_worker_token_issue i
     where i.worker_id = p_worker and i.expires_at < now() - interval '24 hours';

    insert into public.hosted_worker_token_issue (worker_id, assertion_id, expires_at)
    values (p_worker, p_assertion_id, p_expires_at)
    on conflict (worker_id, assertion_id) do nothing;
    get diagnostics v_count = row_count;
    return v_count = 1;
  end
  $$;

revoke all on function evidgate.spend_hosted_worker_assertion(uuid, text, timestamptz)
  from public, evidgate_operator, evidgate_worker, evidgate_worker_sched, evidgate_platform_operator,
       evidgate_operator_auth;
grant execute on function evidgate.spend_hosted_worker_assertion(uuid, text, timestamptz) to evidgate_app;

alter table public.platform_operator_audit
  add column if not exists hosted_worker_id uuid,
  drop constraint if exists platform_operator_audit_hosted_worker_check,
  add constraint platform_operator_audit_hosted_worker_check check (
    action not like 'hosted\_worker.%' or (operator_id is not null and hosted_worker_id is not null)),
  drop constraint if exists platform_operator_audit_hosted_worker_fk,
  add constraint platform_operator_audit_hosted_worker_fk
    foreign key (hosted_worker_id) references public.hosted_worker (id);

-- The three acts need the sign-in the other staff writes need: a live session, signed in recently.
create or replace function evidgate.hosted_worker_create_operator(
  p_token_hashes bytea[],
  p_worker_id uuid,
  p_name text,
  p_public_key bytea,
  p_valid_hours integer,
  p_request_id text)
returns table (outcome text, created_at timestamptz, expires_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_created timestamptz := now();
  v_expires timestamptz;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'hosted workers are not managed inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::timestamptz, null::timestamptz;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::timestamptz, null::timestamptz;
    return;
  end if;

  v_expires := v_created + pg_catalog.make_interval(hours => p_valid_hours);
  insert into public.hosted_worker (id, name, public_key, expires_at, created_by, created_at)
  values (p_worker_id, p_name, p_public_key, v_expires, v_operator, v_created);

  insert into public.platform_operator_audit (actor, action, operator_id, hosted_worker_id, request_id)
  values (v_operator, 'hosted_worker.create', v_operator, p_worker_id,
          case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end);

  return query select 'created'::text, v_created, v_expires;
end
$$;

-- lint: audit-deferred read-or-trigger evidgate.hosted_worker_list_operator
create or replace function evidgate.hosted_worker_list_operator(p_token_hashes bytea[])
returns table (
  outcome text, id uuid, name text, state text,
  created_at timestamptz, expires_at timestamptz, revoked_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
as $$
#variable_conflict use_column
begin
  if evidgate.current_org_id() is not null then
    raise exception 'hosted workers are not managed inside a tenant transaction' using errcode = '23514';
  end if;

  if evidgate.operator_session_holder(p_token_hashes) is null then
    return query select 'unauthenticated'::text, null::uuid, null::text, null::text,
                        null::timestamptz, null::timestamptz, null::timestamptz;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::uuid, null::text, null::text,
                        null::timestamptz, null::timestamptz, null::timestamptz;
    return;
  end if;

  -- The first row says the read was allowed, so an empty fleet is not mistaken for a refusal.
  return query select 'listed'::text, null::uuid, null::text, null::text,
                      null::timestamptz, null::timestamptz, null::timestamptz;
  return query
    select 'worker'::text, w.id, w.name, w.state, w.created_at, w.expires_at, w.revoked_at
      from public.hosted_worker w
     order by w.created_at desc, w.id desc
     limit 200;
end
$$;

create or replace function evidgate.hosted_worker_revoke_operator(
  p_token_hashes bytea[],
  p_worker_id uuid,
  p_request_id text)
returns text
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'hosted workers are not managed inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return 'unauthenticated';
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return 'sign_in_required';
  end if;

  update public.hosted_worker w
     set state = 'revoked', revoked_at = greatest(now(), w.created_at)
   where w.id = p_worker_id and w.state = 'active';
  if not found then
    -- Revoking twice is one act: nothing changes and nothing more is recorded.
    return case when exists (select 1 from public.hosted_worker w where w.id = p_worker_id)
                then 'revoked' else 'not_found' end;
  end if;

  insert into public.platform_operator_audit (actor, action, operator_id, hosted_worker_id, request_id)
  values (v_operator, 'hosted_worker.revoke', v_operator, p_worker_id,
          case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end);

  return 'revoked';
end
$$;

revoke all on function evidgate.hosted_worker_create_operator(bytea[], uuid, text, bytea, integer, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.hosted_worker_create_operator(bytea[], uuid, text, bytea, integer, text)
  to evidgate_operator_auth;
revoke all on function evidgate.hosted_worker_list_operator(bytea[])
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.hosted_worker_list_operator(bytea[]) to evidgate_operator_auth;
revoke all on function evidgate.hosted_worker_revoke_operator(bytea[], uuid, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.hosted_worker_revoke_operator(bytea[], uuid, text) to evidgate_operator_auth;
