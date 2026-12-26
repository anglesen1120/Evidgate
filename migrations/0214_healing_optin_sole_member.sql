-- 0214_healing_optin_sole_member.sql
-- Why: a person who signs up alone must be able to use AI with no second person and no database administrator.
--   (1) A workspace with one active member can never satisfy the two-person rule, so that member may consent alone.
--   (2) Nothing creates a project's first healing_llm_budget row, so a real provider refuses every new project.
-- What: healing_optin.mode (two_person | sole_member); the approver check allows equal persons only in sole_member;
--   the mode of an active consent is frozen like the rest of its approval.
--   evidgate.provision_healing_llm_budget(org, project): security definer that opens a project's FIRST daily budget
--   row with the platform's default caps. The caller names no cap and an existing row is never touched.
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

-- The daily caps of a project nobody has capped yet: 5 USD and 5 000 000 tokens. A platform that wants other
-- defaults replaces this function; the app role can neither replace nor call it.
create or replace function evidgate.healing_llm_default_caps(out cap_cost numeric, out cap_tokens integer)
  language sql
  immutable
  set search_path = ''
  as $$ select 5.000000::numeric, 5000000 $$;

revoke all on function evidgate.healing_llm_default_caps() from public;

-- Only the first row: the daily roll copies it forward, so a cap an operator lowered stays lowered.
create or replace function evidgate.provision_healing_llm_budget(p_org uuid, p_project uuid)
  returns boolean
  language plpgsql
  volatile
  security definer
  set search_path = ''
  as $$
  declare
    v_opened integer;
  begin
    if p_org is null or p_org is distinct from evidgate.current_org_id() then
      raise exception 'provision_healing_llm_budget: not the current organization' using errcode = '42501';
    end if;

    -- A project of another organization fails the composite foreign key.
    insert into public.healing_llm_budget
      (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens)
    select gen_random_uuid(), p_org, p_project, 'daily', (now() at time zone 'utc')::date, d.cap_cost, d.cap_tokens
      from evidgate.healing_llm_default_caps() d
     where not exists (
       select 1 from public.healing_llm_budget b where b.org_id = p_org and b.project_id = p_project)
    on conflict (org_id, project_id, period, period_start) do nothing;

    get diagnostics v_opened = row_count;
    return v_opened > 0;
  end
  $$;

revoke all on function evidgate.provision_healing_llm_budget(uuid, uuid) from public;
grant execute on function evidgate.provision_healing_llm_budget(uuid, uuid) to evidgate_app;
