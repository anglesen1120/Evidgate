-- 0202_identity_agent_key_rotation.sql
-- Why: an agent key is replaced without stopping the agent, and staff can cut off every agent identity of one
--   organization at once.
-- What: public.service_identity gains rotated_to_id and rotation_ends_at; the guard makes a rotation final. The
--   platform trail gains target_org_id (not org_id: it stays a platform table, outside the org scope).
--   evidgate.service_identity_revoke_all_operator revokes one organization's identities
--   for a signed-in operator and records it in the platform trail and in the tenant's audit log.
--
--   | Role                   | Object                                                         | Privileges            |
--   | ---------------------- | -------------------------------------------------------------- | --------------------- |
--   | evidgate_app           | public.service_identity (rotated_to_id, rotation_ends_at)      | UPDATE                |
--   | evidgate_operator_auth | evidgate.service_identity_revoke_all_operator(...)             | EXECUTE               |
--   | every other role       | the same function                                              | none                  |
--
-- Lock: ACCESS EXCLUSIVE on service_identity and platform_operator_audit for the column and constraint changes, one
--   scan of each; lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback (application first): drop the function, restore 0195's guard and 0154's reason check, then drop the
--   constraints, the index and the columns. Dropping rotation_ends_at gives an old key back its full lifetime, so
--   revoke the rotated identities first.
set local lock_timeout = '5s';

alter table public.service_identity
  add column if not exists rotated_to_id uuid,
  add column if not exists rotation_ends_at timestamptz,
  drop constraint if exists service_identity_rotation_check,
  add constraint service_identity_rotation_check check (
    (rotated_to_id is null) = (rotation_ends_at is null)
    and (rotated_to_id is null
         or (rotated_to_id <> id and rotation_ends_at >= created_at and rotation_ends_at <= expires_at))),
  drop constraint if exists service_identity_rotated_to_fk,
  add constraint service_identity_rotated_to_fk
    foreign key (org_id, rotated_to_id) references public.service_identity (org_id, id);

create unique index if not exists service_identity_org_rotated_to_key
  on public.service_identity (org_id, rotated_to_id) where rotated_to_id is not null;

create or replace function evidgate.service_identity_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.pool_id is distinct from old.pool_id
       or new.public_key is distinct from old.public_key
       or new.expires_at is distinct from old.expires_at
       or new.created_by is distinct from old.created_by
       or new.created_at is distinct from old.created_at then
      raise exception 'service_identity_immutable: the key, pool and tenant of an identity never change (UPDATE)'
        using errcode = '23514';
    end if;

    if old.revoked_at is not null and new.revoked_at is distinct from old.revoked_at then
      raise exception 'service_identity_revoked_final: a revocation is never undone or rewritten'
        using errcode = '23514';
    end if;

    if (new.rotated_to_id is distinct from old.rotated_to_id
        or new.rotation_ends_at is distinct from old.rotation_ends_at)
       and (old.rotated_to_id is not null or old.revoked_at is not null) then
      raise exception 'service_identity_rotation_final: an identity is rotated at most once and never after revocation'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

grant update (rotated_to_id, rotation_ends_at) on public.service_identity to evidgate_app;

alter table public.platform_operator_audit
  add column if not exists target_org_id uuid,
  drop constraint if exists platform_operator_audit_reason_check,
  add constraint platform_operator_audit_reason_check check (
    reason is null
    or reason in ('disabled', 'tenant_mismatch')
    or (action = 'service_identity.revoke_all' and char_length(reason) between 1 and 500)),
  drop constraint if exists platform_operator_audit_revoke_all_check,
  add constraint platform_operator_audit_revoke_all_check check (
    action <> 'service_identity.revoke_all'
    or coalesce(operator_id is not null and target_org_id is not null and reason is not null and row_count >= 0, false));

create or replace function evidgate.service_identity_revoke_all_operator(
  p_token_hashes bytea[],
  p_org_id uuid,
  p_reason text,
  p_request_id text,
  p_trace_id text)
returns table (outcome text, revoked integer)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
  v_count integer;
  v_request_id text := case when p_request_id ~ '^[!-~]{1,128}$' then p_request_id end;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'agent identities are not revoked in bulk inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::integer;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::integer;
    return;
  end if;

  if not exists (select 1 from public.organization o where o.id = p_org_id) then
    return query select 'not_found'::text, null::integer;
    return;
  end if;

  -- Create and rotate hold this lock, so no identity is committed behind the update's snapshot.
  perform pg_catalog.pg_advisory_xact_lock(7422, pg_catalog.hashtext(p_org_id::text));

  update public.service_identity s
     set revoked_at = greatest(now(), s.created_at)
   where s.org_id = p_org_id
     and s.revoked_at is null;
  get diagnostics v_count = row_count;

  insert into public.platform_operator_audit (actor, action, operator_id, target_org_id, reason, row_count, request_id)
  values (v_operator, 'service_identity.revoke_all', v_operator, p_org_id, p_reason, v_count, v_request_id);

  -- The tenant sees the act and the count; the staff's reason stays in the platform trail.
  perform evidgate.audit_append_event(
    'platform_operator', 'service_identity.revoke_all', p_org_id, v_operator, 'organization', p_org_id::text,
    pg_catalog.jsonb_build_object('revoked_count', v_count::text), p_request_id, p_trace_id, null);

  return query select 'revoked'::text, v_count;
end
$$;

revoke all on function evidgate.service_identity_revoke_all_operator(bytea[], uuid, text, text, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;
grant execute on function evidgate.service_identity_revoke_all_operator(bytea[], uuid, text, text, text)
  to evidgate_operator_auth;
