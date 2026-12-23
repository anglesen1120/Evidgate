-- The console's way to the platform healing switch.
--
-- The switch row keeps one writer, evidgate.healing_switch_set_system (0105), and its one EXECUTE grantee for a
-- human psql session, evidgate_platform_operator; the runbook path is unchanged. This adds a second definer that the
-- operator-auth role may call. It takes the session token hashes instead of an operator id, so the caller cannot say
-- who it is; it refuses a version other than the one the caller read; and it records the console act with its
-- request id beside the row the switch definer writes.
--
--   | Role                   | Object                                             | Privileges |
--   | ---------------------- | -------------------------------------------------- | ---------- |
--   | evidgate_operator_auth | evidgate.healing_switch_set_system_operator(...)   | EXECUTE    |
--   | every other role       | the same function                                  | none       |
--
-- LOCKS. `alter table public.platform_operator_audit` takes ACCESS EXCLUSIVE for a catalogue change only: the new
-- column has no default and the check is added over it while it is all NULL.
--
-- ROLLBACK: drop function evidgate.healing_switch_set_system_operator(bytea[], text, text, integer, text); the
-- column may stay, nothing else reads it.
set local lock_timeout = '5s';

alter table public.platform_operator_audit
  add column if not exists request_id text,
  drop constraint if exists platform_operator_audit_request_id_check,
  add constraint platform_operator_audit_request_id_check
    check (request_id is null or char_length(request_id) between 1 and 128);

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

revoke all on function evidgate.healing_switch_set_system_operator(bytea[], text, text, integer, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator;
grant execute on function evidgate.healing_switch_set_system_operator(bytea[], text, text, integer, text)
  to evidgate_operator_auth;
