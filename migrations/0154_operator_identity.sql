-- 0154_operator_identity.sql
--
-- Platform staff identity and sessions for the operator ingress. The Api reaches these rows only
-- through a new narrow role, `evidgate_operator_auth`, which holds EXECUTE on four functions and no
-- table privilege. The app role gets nothing, so a leaked app credential cannot mint a staff
-- session; the narrow credential alone cannot either, because a session is matched by a hash keyed
-- with the session pepper, which the database does not hold.
--
--   | Role                       | Object                               | Privileges          |
--   | -------------------------- | ------------------------------------ | ------------------- |
--   | evidgate_operator_auth     | schema evidgate                      | USAGE               |
--   | evidgate_operator_auth     | evidgate.operator_session_open       | EXECUTE             |
--   | evidgate_operator_auth     | evidgate.operator_session_use        | EXECUTE             |
--   | evidgate_operator_auth     | evidgate.operator_session_sign_out   | EXECUTE             |
--   | evidgate_operator_auth     | evidgate.operator_sign_in_refused    | EXECUTE             |
--   | evidgate_platform_operator | evidgate.platform_operator_manage    | EXECUTE             |
--   | every other role, PUBLIC   | the two tables and five functions    | none                |
--
-- Provisioning is a human act in `psql` as `evidgate_platform_operator`: the list is keyed by the
-- exact (issuer, subject) pair, never by e-mail or domain, and no sign-in creates a row.
--
-- Session limits live here and nowhere else: 30 minutes idle, 8 hours absolute, both judged on the
-- database clock. Every provisioning change, sign-in, refused sign-in, sign-out and session end
-- writes `public.platform_operator_audit` in the same transaction: rotation one row per ended
-- session, a disable one row covering all of that operator's sessions. Two things are not audited:
-- the idle slide of a live session, and the removal of
-- sessions that expired more than 30 days ago.
--
-- LOCKS. `alter table public.platform_operator_audit` takes ACCESS EXCLUSIVE for catalogue changes
-- and one CHECK scan of a table that holds one row per operator act; `lock_timeout` bounds the wait.
--
-- ROLLBACK (application first): drop the five functions and `evidgate.operator_sessions_end`, the
-- two guard functions with their tables (`platform_operator_session`, `platform_operator`), remove
-- the two `platform` lines from contracts/rls-exceptions.txt, revoke USAGE on `evidgate` from
-- `evidgate_operator_auth` and drop the role once no connection names it. The audit columns and the
-- relaxed NOT NULLs stay: rows already written use them.
set local lock_timeout = '5s';

do $$
begin
  if not exists (select 1 from pg_catalog.pg_roles where rolname = 'evidgate_operator_auth') then
    create role evidgate_operator_auth nologin noinherit;
  end if;
end
$$;

do $$
declare
  offenders text;
begin
  select string_agg(rolname || ' (' || concat_ws(', ',
           case when rolsuper then 'SUPERUSER' end,
           case when rolbypassrls then 'BYPASSRLS' end,
           case when rolcreatedb then 'CREATEDB' end,
           case when rolcreaterole then 'CREATEROLE' end,
           case when rolreplication then 'REPLICATION' end) || ')', '; ')
    into offenders
    from pg_catalog.pg_roles
   where rolname = 'evidgate_operator_auth'
     and (rolsuper or rolbypassrls or rolcreatedb or rolcreaterole or rolreplication);

  if offenders is not null then
    raise exception 'evidgate_operator_auth carries unsafe attributes (00 §5.4.3): %', offenders;
  end if;
end
$$;

revoke usage on schema public from evidgate_operator_auth;
revoke all on schema evidgate from evidgate_operator_auth;
grant usage on schema evidgate to evidgate_operator_auth;

create table if not exists public.platform_operator (
  id uuid not null default uuidv7(),
  issuer text not null check (issuer like 'https://%' and char_length(issuer) <= 255),
  subject text not null check (subject ~ '^[^[:space:]@]{1,255}$'),
  state text not null default 'enabled' check (state in ('enabled', 'disabled')),
  disabled_at timestamptz,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint platform_operator_pkey primary key (id),
  constraint platform_operator_identity_key unique (issuer, subject),
  constraint platform_operator_disabled_check check ((state = 'disabled') = (disabled_at is not null))
);

create table if not exists public.platform_operator_session (
  id uuid not null default uuidv7(),
  operator_id uuid not null,
  token_hash bytea not null check (octet_length(token_hash) = 32),
  created_at timestamptz not null default now(),
  last_seen_at timestamptz not null default now(),
  idle_expires_at timestamptz not null,
  absolute_expires_at timestamptz not null,
  revoked_at timestamptz,
  revoke_reason text check (revoke_reason in ('signed_out', 'rotated', 'operator_disabled')),
  constraint platform_operator_session_pkey primary key (id),
  constraint platform_operator_session_operator_fkey foreign key (operator_id) references public.platform_operator (id),
  constraint platform_operator_session_token_key unique (token_hash),
  constraint platform_operator_session_deadline_check check (idle_expires_at <= absolute_expires_at),
  constraint platform_operator_session_revoked_check check ((revoked_at is null) = (revoke_reason is null))
);

create index if not exists platform_operator_session_live_idx
  on public.platform_operator_session (operator_id) where revoked_at is null;
create index if not exists platform_operator_session_absolute_idx
  on public.platform_operator_session (absolute_expires_at);

create or replace function evidgate.platform_operator_guard()
returns trigger
language plpgsql
set search_path = ''
as $$
begin
  if new.id <> old.id or new.issuer <> old.issuer or new.subject <> old.subject then
    raise exception 'platform_operator: the identity of a row never changes' using errcode = '23514';
  end if;

  return new;
end
$$;

-- A revoked session is final, and nothing moves a session to another operator, token or absolute end.
create or replace function evidgate.platform_operator_session_guard()
returns trigger
language plpgsql
set search_path = ''
as $$
begin
  if old.revoked_at is not null
     or new.id <> old.id
     or new.operator_id <> old.operator_id
     or new.token_hash <> old.token_hash
     or new.created_at <> old.created_at
     or new.absolute_expires_at <> old.absolute_expires_at then
    raise exception 'platform_operator_session: illegal transition' using errcode = '23514';
  end if;

  return new;
end
$$;

drop trigger if exists platform_operator_guard on public.platform_operator;
create trigger platform_operator_guard before update on public.platform_operator
  for each row execute function evidgate.platform_operator_guard();

drop trigger if exists platform_operator_set_updated_at_and_version on public.platform_operator;
create trigger platform_operator_set_updated_at_and_version before update on public.platform_operator
  for each row execute function public.set_updated_at_and_version();

drop trigger if exists platform_operator_session_guard on public.platform_operator_session;
create trigger platform_operator_session_guard before update on public.platform_operator_session
  for each row execute function evidgate.platform_operator_session_guard();

alter table public.platform_operator enable row level security;
alter table public.platform_operator force row level security;
alter table public.platform_operator_session enable row level security;
alter table public.platform_operator_session force row level security;

drop policy if exists platform_operator_owner on public.platform_operator;
create policy platform_operator_owner on public.platform_operator
  for all to evidgate_owner using (true) with check (true);

drop policy if exists platform_operator_session_owner on public.platform_operator_session;
create policy platform_operator_session_owner on public.platform_operator_session
  for all to evidgate_owner using (true) with check (true);

-- 0001's default privileges hand the app role DML and the operator role SELECT on a new table.
revoke all on public.platform_operator, public.platform_operator_session
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- Identity acts share the platform trail with the switch writes, which keep their mode and version.
alter table public.platform_operator_audit
  alter column new_mode drop not null,
  alter column version drop not null,
  add column if not exists operator_id uuid,
  add column if not exists session_id uuid,
  add column if not exists reason text,
  drop constraint if exists platform_operator_audit_switch_columns_check,
  drop constraint if exists platform_operator_audit_reason_check,
  add constraint platform_operator_audit_switch_columns_check
    check (action not like 'healing.%' or (new_mode is not null and version is not null)),
  add constraint platform_operator_audit_reason_check
    check (reason is null or reason in ('disabled', 'tenant_mismatch'));

-- Ends every live session of one operator and records it once. Only the definers below call it.
create or replace function evidgate.operator_sessions_end(p_operator_id uuid, p_actor uuid)
returns void
language plpgsql
volatile
set search_path = ''
as $$
begin
  update public.platform_operator_session s
     set revoked_at = now(), revoke_reason = 'operator_disabled'
   where s.operator_id = p_operator_id and s.revoked_at is null;

  if found then
    insert into public.platform_operator_audit (actor, action, operator_id)
    values (p_actor, 'operator.session.ended_disabled', p_operator_id);
  end if;
end
$$;

create or replace function evidgate.platform_operator_manage(
  p_action text,
  p_issuer text,
  p_subject text,
  p_actor uuid)
returns table (operator_id uuid, issuer text, subject text, state text, created_at timestamptz, disabled_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
as $$
#variable_conflict use_column
declare
  v_id uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'platform operators are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  if p_action is null or p_action not in ('add', 'disable', 'list') then
    raise exception 'action is not one of add, disable, list' using errcode = 'invalid_parameter_value';
  end if;

  if p_action = 'list' then
    return query
      select o.id, o.issuer, o.subject, o.state, o.created_at, o.disabled_at
        from public.platform_operator o
       order by o.created_at, o.id;
    return;
  end if;

  if p_issuer is null or p_subject is null or p_actor is null then
    raise exception 'add and disable need an issuer, a subject and an actor' using errcode = 'invalid_parameter_value';
  end if;

  if p_action = 'add' then
    insert into public.platform_operator as o (issuer, subject)
    values (p_issuer, p_subject)
    on conflict (issuer, subject) do update
      set state = 'enabled', disabled_at = null
      where o.state = 'disabled'
    returning o.id into v_id;

    if v_id is not null then
      insert into public.platform_operator_audit (actor, action, operator_id)
      values (p_actor, 'operator.add', v_id);
    end if;
  else
    update public.platform_operator o
       set state = 'disabled', disabled_at = now()
     where o.issuer = p_issuer and o.subject = p_subject and o.state = 'enabled'
    returning o.id into v_id;

    if v_id is not null then
      insert into public.platform_operator_audit (actor, action, operator_id)
      values (p_actor, 'operator.disable', v_id);
      perform evidgate.operator_sessions_end(v_id, p_actor);
    end if;
  end if;

  -- The row as it stands; no row means no such operator.
  return query
    select o.id, o.issuer, o.subject, o.state, o.created_at, o.disabled_at
      from public.platform_operator o
     where o.issuer = p_issuer and o.subject = p_subject;
end
$$;

-- Opens a session for an enabled operator. `p_previous_hashes` is what the browser already
-- presented: that session ends as rotated, whichever operator owns it, and each one ended is audited
-- with its own operator and session and the signing-in operator as actor, so a sign-in always
-- leaves the caller on a new session.
create or replace function evidgate.operator_session_open(
  p_issuer text,
  p_subject text,
  p_token_hash bytea,
  p_previous_hashes bytea[])
returns table (outcome text, operator_id uuid, session_id uuid, idle_expires_at timestamptz, absolute_expires_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_state text;
  v_session uuid;
  v_idle timestamptz := now() + interval '30 minutes';
  v_absolute timestamptz := now() + interval '8 hours';
begin
  if evidgate.current_org_id() is not null then
    raise exception 'operator sessions are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  -- The share lock makes a concurrent disable wait, so it also ends the session inserted here.
  select o.id, o.state into v_operator, v_state
    from public.platform_operator o
   where o.issuer = p_issuer and o.subject = p_subject
     for share;

  if v_operator is null then
    return query select 'unknown'::text, null::uuid, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;

  if v_state <> 'enabled' then
    insert into public.platform_operator_audit (actor, action, operator_id, reason)
    values (v_operator, 'operator.sign_in.refused', v_operator, 'disabled');
    return query select 'disabled'::text, null::uuid, null::uuid, null::timestamptz, null::timestamptz;
    return;
  end if;

  with ended as (
    update public.platform_operator_session s
       set revoked_at = now(), revoke_reason = 'rotated'
     where s.token_hash = any (p_previous_hashes) and s.revoked_at is null
    returning s.id, s.operator_id
  )
  insert into public.platform_operator_audit (actor, action, operator_id, session_id)
  select v_operator, 'operator.session.ended_rotated', e.operator_id, e.id
    from ended e;

  -- Bounded cleanup on the only path that grows the table.
  delete from public.platform_operator_session s
   where s.id in (
     select x.id from public.platform_operator_session x
      where x.absolute_expires_at < now() - interval '30 days'
      order by x.absolute_expires_at
      limit 100
        for update skip locked);

  insert into public.platform_operator_session as s (operator_id, token_hash, idle_expires_at, absolute_expires_at)
  values (v_operator, p_token_hash, v_idle, v_absolute)
  returning s.id into v_session;

  insert into public.platform_operator_audit (actor, action, operator_id, session_id)
  values (v_operator, 'operator.sign_in', v_operator, v_session);

  return query select 'opened'::text, v_operator, v_session, v_idle, v_absolute;
end
$$;

-- One request's use of a session: the operator list is read every time, and the idle end slides
-- forward without ever passing the absolute end. No row means the session opens nothing.
create or replace function evidgate.operator_session_use(p_token_hashes bytea[])
returns table (operator_id uuid, session_id uuid, idle_expires_at timestamptz, absolute_expires_at timestamptz)
language plpgsql
volatile
security definer
set search_path = ''
as $$
#variable_conflict use_column
declare
  v_session uuid;
  v_operator uuid;
  v_state text;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'operator sessions are not usable inside a tenant transaction' using errcode = '23514';
  end if;

  select s.id, s.operator_id, o.state into v_session, v_operator, v_state
    from public.platform_operator_session s
    join public.platform_operator o on o.id = s.operator_id
   where s.token_hash = any (p_token_hashes) and s.revoked_at is null;

  if v_session is null then
    return;
  end if;

  if v_state <> 'enabled' then
    perform evidgate.operator_sessions_end(v_operator, v_operator);
    return;
  end if;

  return query
    update public.platform_operator_session s
       set last_seen_at = now(),
           idle_expires_at = least(now() + interval '30 minutes', s.absolute_expires_at)
     where s.id = v_session
       and s.revoked_at is null
       and now() < s.idle_expires_at
       and now() < s.absolute_expires_at
    returning s.operator_id, s.id, s.idle_expires_at, s.absolute_expires_at;
end
$$;

create or replace function evidgate.operator_session_sign_out(p_token_hashes bytea[])
returns boolean
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_session uuid;
  v_operator uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'operator sessions are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  update public.platform_operator_session s
     set revoked_at = now(), revoke_reason = 'signed_out'
   where s.token_hash = any (p_token_hashes) and s.revoked_at is null
  returning s.id, s.operator_id into v_session, v_operator;

  if v_session is null then
    return false;
  end if;

  insert into public.platform_operator_audit (actor, action, operator_id, session_id)
  values (v_operator, 'operator.sign_out', v_operator, v_session);
  return true;
end
$$;

-- Records a sign-in refused outside this file, only for a listed operator; an unknown subject is
-- never written.
create or replace function evidgate.operator_sign_in_refused(p_issuer text, p_subject text, p_reason text)
returns boolean
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_operator uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'operator audit is not writable inside a tenant transaction' using errcode = '23514';
  end if;

  select o.id into v_operator
    from public.platform_operator o
   where o.issuer = p_issuer and o.subject = p_subject;

  if v_operator is null then
    return false;
  end if;

  insert into public.platform_operator_audit (actor, action, operator_id, reason)
  values (v_operator, 'operator.sign_in.refused', v_operator, p_reason);
  return true;
end
$$;

revoke all on function
  evidgate.operator_sessions_end(uuid, uuid),
  evidgate.platform_operator_manage(text, text, text, uuid),
  evidgate.operator_session_open(text, text, bytea, bytea[]),
  evidgate.operator_session_use(bytea[]),
  evidgate.operator_session_sign_out(bytea[]),
  evidgate.operator_sign_in_refused(text, text, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

revoke all on function
  evidgate.platform_operator_guard(),
  evidgate.platform_operator_session_guard()
  from public;

-- One statement per function: scripts/check-rls.py judges each grant's recipients.
grant execute on function evidgate.platform_operator_manage(text, text, text, uuid)
  to evidgate_platform_operator;
grant execute on function evidgate.operator_session_open(text, text, bytea, bytea[])
  to evidgate_operator_auth;
grant execute on function evidgate.operator_session_use(bytea[])
  to evidgate_operator_auth;
grant execute on function evidgate.operator_session_sign_out(bytea[])
  to evidgate_operator_auth;
grant execute on function evidgate.operator_sign_in_refused(text, text, text)
  to evidgate_operator_auth;
