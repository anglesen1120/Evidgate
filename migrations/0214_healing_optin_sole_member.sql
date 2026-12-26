-- 0214_healing_optin_sole_member.sql
-- Why: a workspace with one active member can never satisfy the two-person rule, so that member may consent alone.
--   The record keeps how it was given, so a later reader can tell the two kinds apart.
-- What: healing_optin.mode (two_person | sole_member); the approver check allows equal persons only in sole_member;
--   the mode of an active consent is frozen like the rest of its approval.
-- Order: after 0211.
-- Lock: ACCESS EXCLUSIVE on healing_optin (one row per provider and org) until the migrator commits; the
--   lock_timeout makes a blocked migration fail instead of queueing.
-- Who may set sole_member: the handler, after it has locked the organization row member joins take and counted one
--   active member. The database cannot see that count, so it only binds the mode to the two persons being equal.
-- Rollback: revoke every sole_member row's consent (owner path: delete), restore the approver check and the
--   transition function of 0142, then drop the column.
set local lock_timeout = '5s';

alter table public.healing_optin add column if not exists mode text not null default 'two_person';

alter table public.healing_optin drop constraint if exists healing_optin_mode_check;
alter table public.healing_optin
  add constraint healing_optin_mode_check check (mode in ('two_person', 'sole_member')) not valid;
alter table public.healing_optin validate constraint healing_optin_mode_check;

-- A sole_member row is only ever an approval: a request that nobody has approved yet is always two_person.
alter table public.healing_optin drop constraint if exists healing_optin_approver_check;
alter table public.healing_optin
  add constraint healing_optin_approver_check check (
    case mode
      when 'sole_member' then approved_by is not null and approved_by = requested_by
      else approved_by is null or approved_by <> requested_by
    end) not valid;
alter table public.healing_optin validate constraint healing_optin_approver_check;

create or replace function evidgate.healing_optin_transition() returns trigger
  language plpgsql
  as $$
  begin
    if not ((old.state = 'requested' and new.state = 'active' and old.requested_expires_at > now())
         or (old.state = 'requested' and new.state = 'rejected')
         or (old.state = 'requested' and new.state = 'expired' and old.requested_expires_at <= now())
         or (old.state = 'active' and new.state = 'revoked')) then
      raise exception 'healing_optin_transition: % -> % is not allowed', old.state, new.state
        using errcode = '23514';
    end if;
    if (new.id, new.org_id, new.provider, new.scope, new.requested_by, new.requested_at, new.requested_expires_at)
       is distinct from
       (old.id, old.org_id, old.provider, old.scope, old.requested_by, old.requested_at, old.requested_expires_at) then
      raise exception 'healing_optin_transition: what was requested cannot change' using errcode = '23514';
    end if;
    if old.state = 'active'
       and (new.approved_by, new.approved_at, new.test_data_only_acknowledged, new.mode)
       is distinct from (old.approved_by, old.approved_at, old.test_data_only_acknowledged, old.mode) then
      raise exception 'healing_optin_transition: the approval of an active consent cannot change'
        using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.healing_optin_transition() from public;
grant execute on function evidgate.healing_optin_transition() to evidgate_app;

grant update (mode) on public.healing_optin to evidgate_app;
