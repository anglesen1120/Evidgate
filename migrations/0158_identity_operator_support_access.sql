-- 0158_identity_operator_support_access.sql
--
-- A support grant now names a platform operator (public.platform_operator), not a tenant user, and the
-- operator can file one, list their own and read under an approved one. Until this file the operator
-- column pointed at public."user", which no staff identity has, so no request could be filed.
--
-- EXISTING ROWS. The first statement stops the migration when a grant names an operator that is not in
-- public.platform_operator. Nothing is deleted or rewritten: provision the operator or resolve the row
-- by hand, then run again.
--
-- SEPARATION OF DUTIES. The requester and the approver now live in different tables, so comparing
-- their ids protects nothing. The 0115 CHECK goes; a trigger refuses an approval when the approver's
-- linked Google identity (issuer and subject) is the requesting operator's, and when the operator
-- signs in with another issuer, which it cannot compare. Two different Google accounts of one person
-- cannot be detected by any database rule.
--
-- WHAT EACH ROLE GAINS. evidgate_operator_auth (the staff session credential): EXECUTE on
-- evidgate.support_grant_file and evidgate.support_grant_mine; both derive the operator from a live
-- session, never from an argument. evidgate_operator (the read credential): EXECUTE on
-- evidgate.operator_grant_lookup, evidgate.support_read_record and evidgate.support_access_refused.
-- The application and worker roles gain nothing. Table privileges are unchanged.
--
-- LOCKS. `alter table public.support_grant` takes ACCESS EXCLUSIVE and validates one foreign key and
-- one CHECK over a table that holds only support requests. Dropping the old foreign key also takes
-- ACCESS EXCLUSIVE on public."user" (sign-in reads it), and adding the new one takes SHARE ROW
-- EXCLUSIVE on public.platform_operator, all held to the end of the migration: apply it in a quiet
-- window. `lock_timeout` bounds each wait.
--
-- ROLLBACK (application first): drop the trigger support_grant_separation_guard and the functions
-- created here, restore 0115's evidgate.operator_grant_org / _id / _read_projects / _ok /
-- resolve_active_grant bodies and 0101's evidgate.audit_append_user_event body, drop the two indexes and
-- the request_key / request_hash columns, and restore support_grant_operator_fk to public."user" with
-- support_grant_approver_differs_check. Grants filed by operators cannot satisfy the old foreign key:
-- export them first.
set local lock_timeout = '5s';

do $$
declare
  v_orphans bigint;
begin
  select count(*) into v_orphans
    from public.support_grant g
   where not exists (select 1 from public.platform_operator o where o.id = g.operator_user_id);

  if v_orphans > 0 then
    raise exception
      '0158 stopped: % support_grant row(s) name an operator that is not in platform_operator. Provision the operator or resolve the rows by hand; nothing was changed', v_orphans
      using errcode = '23503';
  end if;
end
$$;

alter table public.support_grant
  drop constraint if exists support_grant_operator_fk,
  drop constraint if exists support_grant_approver_differs_check,
  drop constraint if exists support_grant_request_check,
  add column if not exists request_key text,
  add column if not exists request_hash bytea,
  add constraint support_grant_operator_fk foreign key (operator_user_id) references public.platform_operator (id),
  add constraint support_grant_request_check check (
    (request_key is null and request_hash is null)
    or (request_key is not null and request_hash is not null
        and char_length(request_key) between 1 and 128 and octet_length(request_hash) = 32));

-- One idempotency key per operator, and the operator's own list, newest first.
create unique index if not exists support_grant_operator_request_key_idx
  on public.support_grant (operator_user_id, request_key) where request_key is not null;
create index if not exists support_grant_operator_created_idx
  on public.support_grant (operator_user_id, created_at desc, id desc);

-- lint: audit-deferred trigger-or-read-only evidgate.support_grant_separation_guard, evidgate.operator_current_grant, evidgate.operator_grant_org, evidgate.operator_grant_id, evidgate.operator_grant_read_projects, evidgate.operator_grant_ok, evidgate.operator_grant_lookup, evidgate.operator_session_holder, evidgate.support_grant_mine
-- lint: audit-deferred refusal-writes-a-security-event-only evidgate.support_access_refused

create or replace function evidgate.support_grant_separation_guard()
returns trigger
language plpgsql
security definer
set search_path = ''
as $$
begin
  if old.approved_at is null and new.approved_at is not null and exists (
    select 1
      from public.platform_operator o
     where o.id = new.operator_user_id
       and (o.issuer <> 'https://accounts.google.com'
            or exists (
              select 1
                from public.user_identity i
               where i.provider = 'google' and i.subject = o.subject and i.user_id = new.approved_by))) then
    -- The approve command maps this exact text to `approver_must_differ`.
    raise exception 'support_grant % approver signs in with the identity of the requesting operator', old.id
      using errcode = '23514';
  end if;

  return new;
end
$$;

revoke all on function evidgate.support_grant_separation_guard() from public;

drop trigger if exists support_grant_separation_guard on public.support_grant;
create trigger support_grant_separation_guard before update on public.support_grant
  for each row execute function evidgate.support_grant_separation_guard();

-- The one definition of "the grant this session claims": approved, not revoked, not expired, and its
-- operator still enabled. The two settings name a claim; only a matching row opens anything.
create or replace function evidgate.operator_current_grant()
returns setof public.support_grant
language plpgsql
stable
security definer
set search_path = ''
as $$
declare
  v_grant text := nullif(current_setting('evidgate.support_grant_id', true), '');
  v_user text := nullif(current_setting('evidgate.operator_user_id', true), '');
begin
  if v_grant is null or v_user is null
     or v_grant !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$'
     or v_user !~* '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$' then
    return;
  end if;

  return query
    select g.*
      from public.support_grant g
      join public.platform_operator o
        on o.id = g.operator_user_id and o.state = 'enabled'
     where g.id = v_grant::uuid
       and g.operator_user_id = v_user::uuid
       and g.approved_at is not null
       and g.revoked_at is null
       and g.expires_at > statement_timestamp();
end
$$;

create or replace function evidgate.operator_grant_org() returns uuid
language sql
stable
security definer
set search_path = ''
as $$
  select g.org_id from evidgate.operator_current_grant() g
$$;

create or replace function evidgate.operator_grant_id() returns uuid
language sql
stable
security definer
set search_path = ''
as $$
  select g.id from evidgate.operator_current_grant() g
$$;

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
         where pg_catalog.split_part(s.scope, ':', 2) in ('read', '*'))),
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
          where pg_catalog.split_part(s.scope, ':', 2) = '*'
             or (pg_catalog.split_part(s.scope, ':', 2) = 'read') = (p_action = 'read')))
$$;

drop function if exists evidgate.resolve_active_grant(uuid, uuid);

-- The request-start lookup: every live approved grant of one operator in one org, then at most one
-- ended one, so the caller can tell "no grant" from "the grant ended" in one call.
create or replace function evidgate.operator_grant_lookup(p_operator_id uuid, p_org_id uuid)
returns table (grant_id uuid, scopes text[], project_ids uuid[], active boolean)
language sql
stable
security definer
set search_path = ''
as $$
  with mine as (
    select g.id, g.scopes, g.project_ids, g.expires_at,
           g.revoked_at is null and g.expires_at > statement_timestamp() and o.state = 'enabled' as live
      from public.support_grant g
      join public.platform_operator o on o.id = g.operator_user_id
     where g.operator_user_id = p_operator_id
       and g.org_id = p_org_id
       and g.approved_at is not null)
  select r.id, r.scopes, r.project_ids, r.live
    from (
      select m.id, m.scopes, m.project_ids, m.live, m.expires_at from mine m where m.live
      union all
      (select m.id, m.scopes, m.project_ids, m.live, m.expires_at
         from mine m where not m.live order by m.expires_at desc, m.id limit 1)
    ) r
   -- The caller takes the first grant that covers the read, so the one that lasts longest comes first.
   order by r.live desc, r.expires_at desc, r.id
$$;

-- The audit chain writer of 0101 with the actor kind and the 0127 project tag as parameters, so an
-- operator's row joins the same chain with the same canonical bytes. The tag is not hashed.
create or replace function evidgate.audit_append_event(
  p_actor_type text,
  p_action text,
  p_org_id uuid,
  p_actor uuid,
  p_object_type text,
  p_object_id text,
  p_metadata jsonb,
  p_request_id text,
  p_trace_id text,
  p_project_id uuid)
returns void
language plpgsql
volatile
set search_path = ''
as $$
declare
  v_request_id text;
  v_trace_id text;
  v_request_json text;
  v_trace_json text;
  v_metadata_json text;
  v_tip_seq bigint;
  v_tip_hash bytea;
  v_tip_at timestamptz;
  v_seq bigint;
  v_prev_hash bytea;
  v_created_at timestamptz;
  v_id uuid;
  v_canonical text;
begin
  if p_actor_type is null or p_actor_type not in ('user', 'platform_operator') then
    raise exception 'audit actor type must be user or platform_operator';
  end if;
  if p_metadata is null or p_metadata = '{}'::jsonb
     or pg_catalog.jsonb_typeof(p_metadata) <> 'object'
  then
    raise exception 'audit metadata must be a non-empty object of strings';
  end if;
  if exists (
    select 1 from pg_catalog.jsonb_each(p_metadata) as e
     where pg_catalog.jsonb_typeof(e.value) <> 'string')
  then
    raise exception 'audit metadata values must be strings';
  end if;

  -- Untrusted input: an unacceptable correlation id becomes an absent one.
  v_request_id := case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end;
  v_trace_id := case
                  when p_trace_id ~ '^[0-9a-f]{32}$' and p_trace_id <> repeat('0', 32)
                  then p_trace_id
                end;

  -- The org chain is extended under the application writer's own lock.
  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('audit:' || p_org_id::text));

  select a.seq, a.entry_hash, a.created_at
    into v_tip_seq, v_tip_hash, v_tip_at
    from public.audit_log a
   where a.org_id = p_org_id
   order by a.seq desc
   limit 1;

  v_seq := coalesce(v_tip_seq, 0) + 1;
  v_prev_hash := coalesce(v_tip_hash, pg_catalog.decode(pg_catalog.repeat('00', 32), 'hex'));
  v_created_at := greatest(pg_catalog.clock_timestamp(), coalesce(v_tip_at, '-infinity'::timestamptz));
  v_id := pg_catalog.uuidv7();
  v_request_json := coalesce(pg_catalog.to_jsonb(v_request_id)::text, 'null');
  v_trace_json := coalesce(pg_catalog.to_jsonb(v_trace_id)::text, 'null');

  select '{' || coalesce(pg_catalog.string_agg(
                  pg_catalog.to_jsonb(e.key)::text || ':' || pg_catalog.to_jsonb(e.value)::text,
                  ',' order by e.key collate "C"), '') || '}'
    into v_metadata_json
    from pg_catalog.jsonb_each_text(p_metadata) as e;

  -- RFC 8785 canonical bytes: keys in code-unit order, no whitespace, six fractional digits in UTC.
  v_canonical := pg_catalog.format(
    '{"action":%s,"actor_id":"%s","actor_type":"%s","after_hash":null,"before_hash":null,'
    || '"created_at":"%s","id":"%s","metadata":%s,'
    || '"object_id":%s,"object_type":%s,"org_id":"%s","request_id":%s,"seq":%s,"trace_id":%s}',
    pg_catalog.to_jsonb(p_action)::text,
    p_actor::text,
    p_actor_type,
    pg_catalog.to_char(v_created_at at time zone 'utc', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    v_id::text,
    v_metadata_json,
    pg_catalog.to_jsonb(p_object_id)::text,
    pg_catalog.to_jsonb(p_object_type)::text,
    p_org_id::text,
    v_request_json,
    v_seq,
    v_trace_json);

  insert into public.audit_log
    (id, org_id, seq, actor_type, actor_id, action, object_type, object_id,
     before_hash, after_hash, request_id, trace_id, metadata, prev_hash, entry_hash, created_at, project_id)
  values
    (v_id, p_org_id, v_seq, p_actor_type, p_actor::text, p_action, p_object_type,
     p_object_id, null, null, v_request_id, v_trace_id, p_metadata,
     v_prev_hash, pg_catalog.sha256(v_prev_hash || pg_catalog.convert_to(v_canonical, 'UTF8')), v_created_at,
     p_project_id);
end
$$;

create or replace function evidgate.audit_append_user_event(
  p_action text,
  p_org_id uuid,
  p_actor uuid,
  p_object_type text,
  p_object_id text,
  p_metadata jsonb,
  p_request_id text,
  p_trace_id text)
returns void
language sql
volatile
set search_path = ''
as $$
  select evidgate.audit_append_event(
    'user', p_action, p_org_id, p_actor, p_object_type, p_object_id, p_metadata, p_request_id, p_trace_id, null)
$$;

-- One `support_access` row for an operator act: closed fields only, never a reason or an address.
create or replace function evidgate.support_access_event(
  p_org_id uuid,
  p_project_id uuid,
  p_operator_id uuid,
  p_grant_id uuid,
  p_action text,
  p_refused boolean,
  p_request_id text)
returns void
language sql
volatile
set search_path = ''
as $$
  insert into public.security_event (id, org_id, project_id, type, severity, actor, details, request_id)
  values (
    pg_catalog.uuidv7(), p_org_id, p_project_id, 'support_access',
    case when p_refused then 'critical' else 'warning' end,
    pg_catalog.jsonb_build_object('kind', 'platform_operator', 'id', p_operator_id::text),
    pg_catalog.jsonb_build_object('action', p_action, 'grant_id', p_grant_id::text)
      || case when p_refused then pg_catalog.jsonb_build_object('outcome', 'refused') else '{}'::jsonb end,
    case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end)
$$;

-- Called last inside every read transaction opened under a grant: the grant must still be live, and the
-- audit row commits with the read or the read returns nothing.
create or replace function evidgate.support_read_record(
  p_object_type text,
  p_object_id text,
  p_project_id uuid,
  p_request_id text,
  p_trace_id text)
returns void
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_grant public.support_grant;
begin
  select * into v_grant from evidgate.operator_current_grant();

  -- Queue on the org's audit chain before the check that counts: a revoke that holds it commits first
  -- and is seen here, and one that comes later is chained after this read's row.
  if v_grant.id is not null then
    perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('audit:' || v_grant.org_id::text));
    select * into v_grant from evidgate.operator_current_grant();
  end if;

  if v_grant.id is null or v_grant.expires_at <= clock_timestamp()
     or (p_project_id is not null and not p_project_id = any (v_grant.project_ids)) then
    raise exception 'the support grant is no longer live' using errcode = 'EG001';
  end if;

  if p_object_type is null or p_object_type !~ '^[a-z_]{1,64}$'
     or p_object_id is null or char_length(p_object_id) not between 1 and 200 then
    raise exception 'a support read names an object type and an object id' using errcode = 'invalid_parameter_value';
  end if;

  perform evidgate.audit_append_event(
    'platform_operator', 'support.read', v_grant.org_id, v_grant.operator_user_id, p_object_type, p_object_id,
    pg_catalog.jsonb_build_object('support_grant_id', v_grant.id::text), p_request_id, p_trace_id, p_project_id);
  perform evidgate.support_access_event(
    v_grant.org_id, p_project_id, v_grant.operator_user_id, v_grant.id, 'read', false, p_request_id);
end
$$;

-- A read the grant does not cover, or one after it ended. The org comes from the operator's own grant.
-- One event per grant and minute: a repeating caller cannot flood the tenant's append-only log.
create or replace function evidgate.support_access_refused(p_operator_id uuid, p_grant_id uuid, p_request_id text)
returns void
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_org uuid;
begin
  select g.org_id into v_org
    from public.support_grant g
   where g.id = p_grant_id and g.operator_user_id = p_operator_id and g.approved_at is not null;

  if v_org is not null and not exists (
    select 1
      from public.security_event e
     where e.org_id = v_org
       and e.created_at > statement_timestamp() - interval '1 minute'
       and e.type = 'support_access'
       and e.details ->> 'grant_id' = p_grant_id::text
       and e.details ->> 'outcome' = 'refused') then
    perform evidgate.support_access_event(v_org, null, p_operator_id, p_grant_id, 'read', true, p_request_id);
  end if;
end
$$;

-- The operator behind a live staff session, or NULL. Same conditions as operator_session_use, no slide.
create or replace function evidgate.operator_session_holder(p_token_hashes bytea[])
returns uuid
language sql
stable
security definer
set search_path = ''
as $$
  select s.operator_id
    from public.platform_operator_session s
    join public.platform_operator o on o.id = s.operator_id and o.state = 'enabled'
   where s.token_hash = any (p_token_hashes)
     and s.revoked_at is null
     and now() < s.idle_expires_at
     and now() < s.absolute_expires_at
$$;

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
     or exists (select 1 from pg_catalog.unnest(p_scopes) as s(scope) where s.scope is null or s.scope !~ '^[a-z_]+:read$')
     or p_project_ids is null or cardinality(p_project_ids) not between 1 and 100 then
    raise exception 'a support request names read scopes and 1 to 100 projects' using errcode = 'invalid_parameter_value';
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

-- The caller's own grants, newest first; nothing without a live session.
create or replace function evidgate.support_grant_mine(
  p_token_hashes bytea[],
  p_before_created_at timestamptz,
  p_before_id uuid,
  p_limit integer)
returns table (
  id uuid, org_id uuid, operator_user_id uuid, scopes text[], project_ids uuid[], reason text, state text,
  approved_by uuid, approved_at timestamptz, expires_at timestamptz, revoked_at timestamptz, created_at timestamptz)
language sql
stable
security definer
set search_path = ''
as $$
  -- The same state derivation as the tenant's list: revocation wins over expiry, expiry over approval.
  select g.id, g.org_id, g.operator_user_id, g.scopes, g.project_ids, g.reason,
         case
           when g.revoked_at is not null then 'revoked'
           when g.expires_at <= now() then 'expired'
           when g.approved_at is not null then 'approved'
           else 'requested'
         end,
         g.approved_by, g.approved_at, g.expires_at, g.revoked_at, g.created_at
    from public.support_grant g
   where g.operator_user_id = evidgate.operator_session_holder(p_token_hashes)
     and (p_before_created_at is null or (g.created_at, g.id) < (p_before_created_at, p_before_id))
   order by g.created_at desc, g.id desc
   limit least(greatest(coalesce(p_limit, 1), 1), 201)
$$;

revoke all on function
  evidgate.support_grant_separation_guard(),
  evidgate.operator_current_grant(),
  evidgate.operator_grant_lookup(uuid, uuid),
  evidgate.audit_append_event(text, text, uuid, uuid, text, text, jsonb, text, text, uuid),
  evidgate.support_access_event(uuid, uuid, uuid, uuid, text, boolean, text),
  evidgate.support_read_record(text, text, uuid, text, text),
  evidgate.support_access_refused(uuid, uuid, text),
  evidgate.operator_session_holder(bytea[]),
  evidgate.support_grant_file(bytea[], uuid, text[], uuid[], text, timestamptz, text, bytea, text, text),
  evidgate.support_grant_mine(bytea[], timestamptz, uuid, integer)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- One statement per function: scripts/check-rls.py judges each grant's recipients.
grant execute on function evidgate.operator_grant_lookup(uuid, uuid) to evidgate_operator;
grant execute on function evidgate.support_read_record(text, text, uuid, text, text) to evidgate_operator;
grant execute on function evidgate.support_access_refused(uuid, uuid, text) to evidgate_operator;
grant execute on function evidgate.support_grant_file(bytea[], uuid, text[], uuid[], text, timestamptz, text, bytea, text, text)
  to evidgate_operator_auth;
grant execute on function evidgate.support_grant_mine(bytea[], timestamptz, uuid, integer)
  to evidgate_operator_auth;
