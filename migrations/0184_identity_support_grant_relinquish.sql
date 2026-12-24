-- 0184_identity_support_grant_relinquish.sql
--
-- A staff operator gives their own support grant back. A pending request is withdrawn and an approved grant
-- ends at once; the tenant sees one `support_grant.revoke` audit row whose actor is the operator, and one
-- `support_access` event `revoked`. Nothing is mailed and no outbox row is written. The tenant
-- administrator's own revoke is unchanged.
--
-- evidgate.support_grant_relinquish derives the operator from the live staff session only
-- (operator_session_holder), and selects the row by id AND that operator, so another operator's grant and
-- an unknown id give the same `not_found`. Outcomes: `unauthenticated`, `not_found`, `revoked` (the one
-- transition), `already_revoked` and `expired` (the grant had already ended: nothing is written).
--
-- The second change is evidgate.support_read_record, re-created from 0158 with one addition: a read of a
-- `usage_summary` also puts the billing month it names in the audit metadata, from the same transaction
-- clock the usage read itself uses to pick that month, so the tenant can see which period was read.
--
-- WHAT EACH ROLE GAINS. evidgate_operator_auth: EXECUTE on evidgate.support_grant_relinquish. Nothing else
-- changes: support_read_record keeps its signature, its owner and its single grantee (evidgate_operator).
--
-- LOCKS. The grant row is locked FOR NO KEY UPDATE before the org's audit chain advisory lock, the order
-- the tenant's revoke takes. FOR NO KEY UPDATE does not conflict with the FOR KEY SHARE a plan-assignment
-- insert takes on the grant while it holds the same audit advisory lock, so the two cannot deadlock;
-- `lock_timeout` bounds each wait and the caller maps lock-not-available to the audit-busy answer. A
-- second concurrent call waits for the row, then reads the ended grant and writes nothing. `create or
-- replace` takes no lock on a table.
--
-- ROLLBACK (application first): drop evidgate.support_grant_relinquish(bytea[], uuid, text, text) and
-- re-run 0158's evidgate.support_read_record body (without the `period` key).
set local lock_timeout = '5s';

-- Called last inside every read transaction opened under a grant: the grant must still be live, and the
-- audit row commits with the read or the read returns nothing. A usage_summary row also names its period.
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
  v_metadata jsonb;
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

  v_metadata := pg_catalog.jsonb_build_object('support_grant_id', v_grant.id::text);
  if p_object_type = 'usage_summary' then
    v_metadata := v_metadata || pg_catalog.jsonb_build_object(
      'period', pg_catalog.to_char(pg_catalog.transaction_timestamp() at time zone 'UTC', 'YYYY-MM'));
  end if;

  perform evidgate.audit_append_event(
    'platform_operator', 'support.read', v_grant.org_id, v_grant.operator_user_id, p_object_type, p_object_id,
    v_metadata, p_request_id, p_trace_id, p_project_id);
  perform evidgate.support_access_event(
    v_grant.org_id, p_project_id, v_grant.operator_user_id, v_grant.id, 'read', false, p_request_id);
end
$$;

create or replace function evidgate.support_grant_relinquish(
  p_token_hashes bytea[],
  p_grant_id uuid,
  p_request_id text,
  p_trace_id text)
returns table (outcome text)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
  v_grant public.support_grant;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'support grants are not given back inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text;
    return;
  end if;

  -- The requester is the session's operator and nobody else: a foreign or unknown id selects no row.
  -- FOR NO KEY UPDATE (not FOR UPDATE) so a plan assignment holding the same audit chain lock can still
  -- insert its grant FK (FOR KEY SHARE) without waiting on this row.
  select g.* into v_grant
    from public.support_grant g
   where g.id = p_grant_id and g.operator_user_id = v_operator
     for no key update;

  if v_grant.id is null then
    return query select 'not_found'::text;
    return;
  end if;

  -- The same precedence as the grant list: revocation wins over expiry.
  if v_grant.revoked_at is not null then
    return query select 'already_revoked'::text;
    return;
  end if;
  if v_grant.expires_at <= now() then
    return query select 'expired'::text;
    return;
  end if;

  update public.support_grant
     set revoked_at = pg_catalog.statement_timestamp()
   where id = v_grant.id;

  perform evidgate.audit_append_event(
    'platform_operator', 'support_grant.revoke', v_grant.org_id, v_operator, 'support_grant', v_grant.id::text,
    pg_catalog.jsonb_build_object('support_grant_id', v_grant.id::text), p_request_id, p_trace_id, null);
  perform evidgate.support_access_event(v_grant.org_id, null, v_operator, v_grant.id, 'revoked', false, p_request_id);

  return query select 'revoked'::text;
end
$$;

revoke all on function evidgate.support_grant_relinquish(bytea[], uuid, text, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- One statement per function: scripts/check-rls.py judges each grant's recipients.
grant execute on function evidgate.support_grant_relinquish(bytea[], uuid, text, text) to evidgate_operator_auth;
