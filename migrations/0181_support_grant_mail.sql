-- 0181_support_grant_mail.sql
-- Why: a support request, its approval and its expiry each tell the organization's administrators by mail, and the
--   mail needs the administrators' addresses, which the app role cannot read (public."user" and the roles it joins).
-- What: widens the notification template list with support_grant_requested and support_grant_expired; adds the
--   `scopes` key to the params allowlist (notification_params_valid); evidgate.support_grant_file also queues the
--   request mail's outbox row, for a newly filed grant only, in the filing's own transaction;
--   evidgate.tenant_admin_mail_recipients answers the active tenant administrators of the current tenant.
-- Order: after 0180; the migrator refuses a gap.
-- Lock: the template CHECK is added NOT VALID (no scan under ACCESS EXCLUSIVE) and validated after, which takes
--   SHARE UPDATE EXCLUSIVE; the function replacements take no table lock. The lock_timeout makes a blocked migration
--   fail instead of queueing.
-- Rollback: restore support_grant_file from 0178 and notification_params_valid from 0166, narrow
--   notification_template_check to the three older templates once no row names the new ones, and drop
--   evidgate.tenant_admin_mail_recipients(integer). Roll the applications back first.
set local lock_timeout = '5s';

-- A pending row that names a template the check does not know cannot exist, so widening needs no data change.
alter table public.notification
  drop constraint if exists notification_template_check,
  add constraint notification_template_check check (
    template in ('invite', 'support_grant', 'quota_warning', 'support_grant_requested', 'support_grant_expired'))
    not valid;
alter table public.notification validate constraint notification_template_check;

-- 0166's function with one more key: `scopes` holds the comma-separated scope codes of a support grant.
create or replace function evidgate.notification_params_valid(p_params jsonb) returns boolean
  language sql
  immutable
  set search_path = ''
  as $$
    select coalesce(
      case when jsonb_typeof(p_params) = 'object' and octet_length(p_params::text) <= 2048 then
        not exists (
          select 1
            from jsonb_each(p_params) as entry
           where entry.key not in ('organization_name', 'membership_id', 'invite_version', 'expires_at', 'metric',
                                   'used_percent', 'period', 'scopes')
              or jsonb_typeof(entry.value) not in ('string', 'number', 'boolean')
              or char_length(entry.value #>> '{}') > 200
              or (entry.value #>> '{}') ~ '[\u0001-\u001f\u007f-\u009f]'
              or (entry.value #>> '{}') ~ 'evgi_[0-9A-Za-z]{12}_')
      else false end,
      false)
  $$;

revoke all on function evidgate.notification_params_valid(jsonb) from public;
grant execute on function evidgate.notification_params_valid(jsonb) to evidgate_app;

-- support_grant_file as 0178 left it, plus the outbox row of the request mail.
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

-- The app role cannot read public."user" or hold a role join across members. This answers the active members of the
-- current tenant that hold the built-in tenant_admin role: the address they were invited under, the account's
-- language, the organization's name, and how many there are before the limit.
-- lint: audit-deferred read-only evidgate.tenant_admin_mail_recipients
create or replace function evidgate.tenant_admin_mail_recipients(p_limit integer)
returns table (membership_id uuid, email text, locale text, organization_name text, total bigint)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select m.id, m.invited_email, coalesce(u.preferred_locale, 'en'), o.name, count(*) over ()
      from public.membership as m
      join public.organization as o on o.id = m.org_id
      left join public."user" as u on u.id = m.user_id
     where m.org_id = evidgate.current_org_id()
       and m.status = 'active'
       -- A disabled account cannot sign in, so it is not told either; an address with no account yet is kept.
       and (u.id is null or u.status = 'active')
       and exists (
         select 1
           from public.membership_role as mr
           join public.role as r on r.id = mr.role_id
          where mr.org_id = m.org_id
            and mr.membership_id = m.id
            and r.org_id is null
            and r.is_builtin
            and r.code = 'tenant_admin')
     order by m.created_at, m.id
     limit least(greatest(p_limit, 1), 100)
  $$;

revoke all on function evidgate.tenant_admin_mail_recipients(integer) from public;
grant execute on function evidgate.tenant_admin_mail_recipients(integer) to evidgate_app;
