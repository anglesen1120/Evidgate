-- The console's stop and restore of AI need a recent sign-in.
--
-- The switch definer of the console (0164) now answers `sign_in_required` to a session whose sign-in is older than
-- fifteen minutes, the age the secret writes of 0162 already ask for. The human psql path,
-- evidgate.healing_switch_set_system, is unchanged: it is the emergency stop that needs no console session.
--
-- evidgate.operator_signed_in_recently says the same thing to the API, which asks before a secret is sent to an
-- outside check; the writing definers stay the last word.
--
--   | Role                   | Object                                             | Privileges |
--   | ---------------------- | -------------------------------------------------- | ---------- |
--   | evidgate_operator_auth | evidgate.operator_signed_in_recently(bytea[])      | EXECUTE    |
--   | evidgate_operator_auth | evidgate.healing_switch_set_system_operator(...)   | EXECUTE (kept by create or replace) |
--   | every other role       | the same functions                                 | none       |
--
-- ROLLBACK: create or replace the function of 0164, then drop function evidgate.operator_signed_in_recently(bytea[]).
set local lock_timeout = '5s';

create or replace function evidgate.operator_signed_in_recently(p_token_hashes bytea[])
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select exists (
    select 1
      from public.platform_operator_session s
     where s.token_hash = any (p_token_hashes)
       and s.revoked_at is null
       and s.operator_id = evidgate.operator_session_holder(p_token_hashes)
       and s.created_at >= now() - interval '15 minutes')
$$;

revoke all on function evidgate.operator_signed_in_recently(bytea[])
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.operator_signed_in_recently(bytea[]) to evidgate_operator_auth;

create or replace function evidgate.healing_switch_set_system_operator(
  p_token_hashes bytea[],
  p_mode text,
  p_reason text,
  p_expected_version integer,
  p_request_id text)
returns table (outcome text, mode text, reason text, set_by uuid, at timestamptz, version integer)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
  v_old_mode text;
  v_current integer;
  v_set record;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'healing switch: the system row is not writable inside a tenant transaction (org %)', evidgate.current_org_id()
      using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::text, null::text, null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::text, null::text, null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  -- The lock makes the comparison hold: a concurrent write is waited for and then seen.
  select h.mode, h.version
    into v_old_mode, v_current
    from public.healing_switch h
   where h.scope = 'system'
     for update;

  if p_expected_version is null or coalesce(v_current, 0) <> p_expected_version then
    return query select 'stale'::text, null::text, null::text, null::uuid, null::timestamptz, null::integer;
    return;
  end if;

  begin
    select s.mode, s.reason, s.set_by, s.at, s.version
      into v_set
      from evidgate.healing_switch_set_system(p_mode, p_reason, v_operator) s;

    -- With no row there was nothing to lock: a first write that lost to another one is undone, not applied over it.
    if v_set.version <> p_expected_version + 1 then
      raise exception 'healing switch: the system row changed' using errcode = 'EG412';
    end if;

    insert into public.platform_operator_audit (actor, action, operator_id, old_mode, new_mode, version, request_id)
    values (v_operator, 'healing.switch.console_set', v_operator, v_old_mode, v_set.mode, v_set.version, p_request_id);
  exception when sqlstate 'EG412' then
    return query select 'stale'::text, null::text, null::text, null::uuid, null::timestamptz, null::integer;
    return;
  end;

  return query select 'set'::text, v_set.mode, v_set.reason, v_set.set_by, v_set.at, v_set.version;
end
$$;
