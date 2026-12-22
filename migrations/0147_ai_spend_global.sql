-- 0147_ai_spend_global.sql
--
-- Why: the provider key is Evidgate's own, so its spend needs a platform-wide daily ceiling and a ceiling per tenant;
-- data that leaves must be on record before it leaves; and the reserve reaper must not read the whole credit history.
--
-- WHAT IS ADDED.
--   * `ai_spend_global` (platform table, no org): micro-credit held or spent per UTC day, and when the 80 % alert was
--     claimed. No application role may touch it; only the trigger below moves it.
--   * `ai_credit_open_reserve`: one row per reserve that no consume or refund has settled. It replaces the history scan
--     of `evidgate.stale_ai_credit_reserves`.
--   * `ai_credit_account.period_cap_micro` (null: no ceiling beyond the balance; set by an operator), `period_start` and
--     `period_spent_micro`: the tenant ceiling per UTC calendar month.
--   * `evidgate.ai_credit_entry_spend()`: the one writer of the three above. A reserve adds its hold to the day and the
--     month, and is refused with SQLSTATE `EG001` (day) or `EG002` (tenant month) when the hold does not fit; the
--     day's ceiling is read from the transaction setting `evidgate.ai_spend_cap_micro` (unset: no ceiling). The check
--     and the add are one statement, so concurrent reserves cannot pass it. A consume or refund gives the unused hold
--     back to the month of the reserve, and moves the day by what the provider may have charged (`platform_micro`,
--     else the consumed amount) minus the hold, so an unknown outcome stays counted and a cost above the hold adds.
--     The entry that first brings a day to 80 % of the ceiling claims the alert and leaves `<day> <spent>` in
--     `evidgate.ai_spend_alert`.
--   * `ai_credit_entry.platform_micro`: that platform amount, on a consume or refund only.
--   * `ai_transfer_intent`: written and committed before a payload is handed to the provider; resolved once, by the
--     `healing_llm_call` row that records the attempt.
--   * `healing_llm_call.cost_micro` / `unavailable_reason`: the metered cost, or why there is none.
--
-- Order: after 0146.
-- Purge order for the owner erasure path: `ai_transfer_intent` before `healing_llm_call`, `healing_optin` and
-- `incident`;
-- `ai_credit_open_reserve` goes with its entry (cascade).
-- Rollback (forward-only in production): drop the spend trigger and function, restore the 0141 reaper function and its
-- index, drop the two new tables, `ai_spend_global`, the account columns and the two call columns.

set local lock_timeout = '5s';

-- ---------------------------------------------------------------------------------------------------------------
-- (a) platform spend per UTC day
-- ---------------------------------------------------------------------------------------------------------------

create table if not exists public.ai_spend_global (
  id uuid not null default uuidv7(),
  day date not null,
  spent_micro bigint not null,
  alerted_at timestamptz,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint ai_spend_global_pkey primary key (id),
  constraint ai_spend_global_day_key unique (day),
  constraint ai_spend_global_spent_check check (spent_micro >= 0),
  constraint ai_spend_global_version_check check (version >= 1)
);

drop trigger if exists ai_spend_global_set_updated_at_and_version on public.ai_spend_global;
create trigger ai_spend_global_set_updated_at_and_version
  before update on public.ai_spend_global
  for each row execute function public.set_updated_at_and_version();

alter table public.ai_spend_global enable row level security;
alter table public.ai_spend_global force row level security;

drop policy if exists ai_spend_global_owner on public.ai_spend_global;
create policy ai_spend_global_owner on public.ai_spend_global
  for all to evidgate_owner using (true) with check (true);

revoke all on public.ai_spend_global from evidgate_app;
revoke all on public.ai_spend_global from evidgate_operator;
revoke all on public.ai_spend_global from evidgate_worker_sched;

-- ---------------------------------------------------------------------------------------------------------------
-- (b) open reserves and the tenant ceiling
-- ---------------------------------------------------------------------------------------------------------------

create table if not exists public.ai_credit_open_reserve (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  call_id uuid not null,
  amount_micro bigint not null,
  reserved_at timestamptz not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint ai_credit_open_reserve_pkey primary key (id),
  constraint ai_credit_open_reserve_org_id_key unique (org_id, id),
  constraint ai_credit_open_reserve_call_key unique (org_id, call_id),
  -- The row is keyed by its reserve entry, so erasing the entry erases it.
  constraint ai_credit_open_reserve_entry_fk foreign key (org_id, id)
    references public.ai_credit_entry (org_id, id) on delete cascade,
  constraint ai_credit_open_reserve_amount_check check (amount_micro > 0),
  constraint ai_credit_open_reserve_version_check check (version >= 1)
);

-- The reaper's read: oldest open reserves first.
create index if not exists ai_credit_open_reserve_age_idx
  on public.ai_credit_open_reserve (reserved_at, id);

drop trigger if exists ai_credit_open_reserve_set_updated_at_and_version on public.ai_credit_open_reserve;
create trigger ai_credit_open_reserve_set_updated_at_and_version
  before update on public.ai_credit_open_reserve
  for each row execute function public.set_updated_at_and_version();

alter table public.ai_credit_open_reserve enable row level security;
alter table public.ai_credit_open_reserve force row level security;

drop policy if exists ai_credit_open_reserve_tenant on public.ai_credit_open_reserve;
create policy ai_credit_open_reserve_tenant on public.ai_credit_open_reserve
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists ai_credit_open_reserve_owner_backfill on public.ai_credit_open_reserve;
create policy ai_credit_open_reserve_owner_backfill on public.ai_credit_open_reserve
  for all to evidgate_owner using (true) with check (true);

revoke insert, update, delete on public.ai_credit_open_reserve from evidgate_app;
grant select on public.ai_credit_open_reserve to evidgate_app;
revoke all on public.ai_credit_open_reserve from evidgate_operator;
revoke all on public.ai_credit_open_reserve from evidgate_worker_sched;

alter table public.ai_credit_account add column if not exists period_cap_micro bigint;
alter table public.ai_credit_account add column if not exists period_start date;
alter table public.ai_credit_account add column if not exists period_spent_micro bigint not null default 0;

alter table public.ai_credit_account drop constraint if exists ai_credit_account_period_cap_check;
alter table public.ai_credit_account add constraint ai_credit_account_period_cap_check
  check (period_cap_micro is null or period_cap_micro >= 0) not valid;
alter table public.ai_credit_account validate constraint ai_credit_account_period_cap_check;

alter table public.ai_credit_account drop constraint if exists ai_credit_account_period_spent_check;
alter table public.ai_credit_account add constraint ai_credit_account_period_spent_check
  check (period_spent_micro >= 0) not valid;
alter table public.ai_credit_account validate constraint ai_credit_account_period_spent_check;

-- Existing entries: open reserves, the spend of each reserve day, and the current month of each account.
insert into public.ai_credit_open_reserve (id, org_id, project_id, call_id, amount_micro, reserved_at)
select r.id, r.org_id, r.project_id, r.call_id, r.amount_micro, r.created_at
  from public.ai_credit_entry r
 where r.kind = 'reserve'
   and not exists (
     select 1
       from public.ai_credit_entry s
      where s.org_id = r.org_id and s.call_id = r.call_id and s.kind in ('consume', 'refund'))
on conflict do nothing;

with held as (
  select r.org_id, r.account_id, r.created_at,
         r.amount_micro - coalesce(s.released_micro - case when s.kind = 'consume' then s.amount_micro else 0 end, 0)
           as micro
    from public.ai_credit_entry r
    left join public.ai_credit_entry s
      on s.org_id = r.org_id and s.call_id = r.call_id and s.kind in ('consume', 'refund')
   where r.kind = 'reserve'),
days as (
  insert into public.ai_spend_global (day, spent_micro)
  select (created_at at time zone 'utc')::date, sum(micro)::bigint
    from held
   group by 1
  on conflict (day) do nothing)
update public.ai_credit_account a
   set period_start = m.month,
       period_spent_micro = m.micro
  from (
    select org_id, account_id, date_trunc('month', now() at time zone 'utc')::date as month, sum(micro)::bigint as micro
      from held
     where date_trunc('month', created_at at time zone 'utc') = date_trunc('month', now() at time zone 'utc')
     group by org_id, account_id) m
 where a.org_id = m.org_id and a.id = m.account_id;

alter table public.ai_credit_entry add column if not exists platform_micro bigint;

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_platform_check;
alter table public.ai_credit_entry add constraint ai_credit_entry_platform_check
  check (platform_micro is null or (platform_micro >= 0 and kind in ('consume', 'refund'))) not valid;
alter table public.ai_credit_entry validate constraint ai_credit_entry_platform_check;

create or replace function evidgate.ai_credit_entry_spend() returns trigger
  language plpgsql
  security definer
  set search_path = ''
  as $$
  declare
    v_day date;
    v_month date;
    v_cap bigint;
    v_spent bigint;
    v_unused bigint;
    v_delta bigint;
    v_reserved_at timestamptz;
  begin
    -- A definer body: refuse to run for any table but the one it keeps the counters of.
    if tg_relid <> 'public.ai_credit_entry'::regclass then
      raise exception 'ai_credit_entry_spend: attached to the wrong table' using errcode = '42501';
    end if;
    v_cap := nullif(current_setting('evidgate.ai_spend_cap_micro', true), '')::bigint;

    if new.kind = 'reserve' then
      v_day := (new.created_at at time zone 'utc')::date;
      v_month := date_trunc('month', new.created_at at time zone 'utc')::date;

      insert into public.ai_credit_open_reserve (id, org_id, project_id, call_id, amount_micro, reserved_at)
      values (new.id, new.org_id, new.project_id, new.call_id, new.amount_micro, new.created_at);

      update public.ai_credit_account a
         set period_start = v_month,
             period_spent_micro =
               case when a.period_start = v_month then a.period_spent_micro else 0 end + new.amount_micro
       where a.org_id = new.org_id and a.id = new.account_id
         and (a.period_cap_micro is null
              or case when a.period_start = v_month then a.period_spent_micro else 0 end
                 <= a.period_cap_micro - new.amount_micro);
      if not found then
        raise exception 'ai_credit_entry_spend: the hold does not fit the tenant ceiling' using errcode = 'EG002';
      end if;

      insert into public.ai_spend_global as g (day, spent_micro)
      select v_day, new.amount_micro where v_cap is null or new.amount_micro <= v_cap
      on conflict (day) do update
        set spent_micro = g.spent_micro + excluded.spent_micro
        where v_cap is null or g.spent_micro <= v_cap - excluded.spent_micro
      returning g.spent_micro into v_spent;
      if v_spent is null then
        raise exception 'ai_credit_entry_spend: the hold does not fit the daily ceiling' using errcode = 'EG001';
      end if;
    elsif new.kind in ('consume', 'refund') then
      delete from public.ai_credit_open_reserve r
       where r.org_id = new.org_id and r.call_id = new.call_id
      returning r.reserved_at into v_reserved_at;

      if v_reserved_at is not null then
        v_unused := new.released_micro - case when new.kind = 'consume' then new.amount_micro else 0 end;
        if v_unused > 0 then
          update public.ai_credit_account
             set period_spent_micro = greatest(period_spent_micro - v_unused, 0)
           where org_id = new.org_id and id = new.account_id
             and period_start = date_trunc('month', v_reserved_at at time zone 'utc')::date;
        end if;

        v_delta := coalesce(new.platform_micro, case when new.kind = 'consume' then new.amount_micro else 0 end)
                   - new.released_micro;
        if v_delta <> 0 then
          v_day := (v_reserved_at at time zone 'utc')::date;
          update public.ai_spend_global
             set spent_micro =
                   case when v_delta > 0 and spent_micro > 9223372036854775807 - v_delta then 9223372036854775807
                        else greatest(spent_micro + v_delta, 0) end
           where day = v_day
          returning spent_micro into v_spent;
          -- Only a cost above the hold can newly reach the alert line here.
          if v_delta < 0 then
            v_spent := null;
          end if;
        end if;
      end if;
    end if;

    if v_cap is not null and v_spent is not null then
      update public.ai_spend_global
         set alerted_at = now()
       where day = v_day and alerted_at is null and spent_micro >= v_cap - v_cap / 5;
      if found then
        perform set_config('evidgate.ai_spend_alert', v_day::text || ' ' || v_spent::text, true);
      end if;
    end if;

    return null;
  end
  $$;

-- Firing needs no EXECUTE; without it no role can attach this definer body to a table of its own.
revoke all on function evidgate.ai_credit_entry_spend() from public;

drop trigger if exists ai_credit_entry_spend on public.ai_credit_entry;
create trigger ai_credit_entry_spend
  after insert on public.ai_credit_entry
  for each row execute function evidgate.ai_credit_entry_spend();

create or replace function evidgate.stale_ai_credit_reserves(p_before timestamptz, p_limit integer)
returns table (org_id uuid, project_id uuid, call_id uuid, amount_micro bigint)
language sql
stable
security definer
set search_path = ''
as $$
  select r.org_id, r.project_id, r.call_id, r.amount_micro
    from public.ai_credit_open_reserve r
   where r.reserved_at < least(p_before, now())
   order by r.reserved_at, r.id
   limit greatest(1, least(coalesce(p_limit, 1), 1000))
$$;

revoke all on function evidgate.stale_ai_credit_reserves(timestamptz, integer) from public;
grant execute on function evidgate.stale_ai_credit_reserves(timestamptz, integer) to evidgate_worker_sched;

drop index if exists public.ai_credit_entry_reserve_created_idx;

-- ---------------------------------------------------------------------------------------------------------------
-- (c) metered cost of an attempt
-- ---------------------------------------------------------------------------------------------------------------

alter table public.healing_llm_call add column if not exists cost_micro bigint;
alter table public.healing_llm_call add column if not exists unavailable_reason text;

-- Rows written before this migration carry neither.
alter table public.healing_llm_call drop constraint if exists healing_llm_call_cost_micro_check;
alter table public.healing_llm_call add constraint healing_llm_call_cost_micro_check check (
  (cost_micro is null or cost_micro >= 0)
  and (unavailable_reason is null
       or (cost_micro is null and unavailable_reason in ('provider_reported_no_cost', 'outcome_unknown')))) not valid;
alter table public.healing_llm_call validate constraint healing_llm_call_cost_micro_check;

grant insert (cost_micro, unavailable_reason) on public.healing_llm_call to evidgate_app;

-- The monthly usage read of one organization.
create index if not exists healing_llm_call_org_created_idx
  on public.healing_llm_call (org_id, created_at);

-- ---------------------------------------------------------------------------------------------------------------
-- (d) the record that precedes a send
-- ---------------------------------------------------------------------------------------------------------------

create table if not exists public.ai_transfer_intent (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  incident_id uuid,
  candidate_id uuid,
  purpose text not null,
  model text not null,
  prompt_version text not null,
  attempt integer not null,
  provider text not null,
  optin_id uuid not null,
  request_hash text not null,
  redaction_report jsonb not null,
  tokens integer not null,
  cost numeric(12,6) not null,
  call_id uuid,
  resolved_at timestamptz,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint ai_transfer_intent_pkey primary key (id),
  constraint ai_transfer_intent_org_id_key unique (org_id, id),
  constraint ai_transfer_intent_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint ai_transfer_intent_optin_fk foreign key (org_id, optin_id)
    references public.healing_optin (org_id, id),
  constraint ai_transfer_intent_call_fk foreign key (org_id, project_id, call_id)
    references public.healing_llm_call (org_id, project_id, id),
  constraint ai_transfer_intent_incident_fk foreign key (org_id, incident_id)
    references public.incident (org_id, id),
  constraint ai_transfer_intent_purpose_check
    check (purpose in ('authoring_generation', 'triage_hypothesis', 'candidate_generation')),
  constraint ai_transfer_intent_attempt_check check (attempt >= 1),
  constraint ai_transfer_intent_provider_check check (char_length(provider) between 1 and 253),
  constraint ai_transfer_intent_hash_check check (request_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint ai_transfer_intent_usage_check check (tokens >= 0 and cost >= 0),
  constraint ai_transfer_intent_resolution_check check ((resolved_at is null) = (call_id is null)),
  constraint ai_transfer_intent_version_check check (version >= 1)
);

-- The resolver's read: oldest unresolved records first.
create index if not exists ai_transfer_intent_open_idx
  on public.ai_transfer_intent (created_at, id) where resolved_at is null;
create index if not exists ai_transfer_intent_project_idx
  on public.ai_transfer_intent (org_id, project_id);
create index if not exists ai_transfer_intent_optin_idx
  on public.ai_transfer_intent (org_id, optin_id);
create index if not exists ai_transfer_intent_call_idx
  on public.ai_transfer_intent (org_id, call_id) where call_id is not null;
create index if not exists ai_transfer_intent_incident_idx
  on public.ai_transfer_intent (org_id, incident_id) where incident_id is not null;

drop trigger if exists ai_transfer_intent_set_updated_at_and_version on public.ai_transfer_intent;
create trigger ai_transfer_intent_set_updated_at_and_version
  before update on public.ai_transfer_intent
  for each row execute function public.set_updated_at_and_version();

create or replace function evidgate.ai_transfer_intent_transition() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if old.resolved_at is not null or new.resolved_at is null then
      raise exception 'ai_transfer_intent_transition: a record is resolved exactly once' using errcode = '23514';
    end if;
    if (new.id, new.org_id, new.project_id, new.incident_id, new.candidate_id, new.purpose, new.model,
        new.prompt_version, new.attempt, new.provider, new.optin_id, new.request_hash, new.redaction_report,
        new.tokens, new.cost, new.created_at)
       is distinct from
       (old.id, old.org_id, old.project_id, old.incident_id, old.candidate_id, old.purpose, old.model,
        old.prompt_version, old.attempt, old.provider, old.optin_id, old.request_hash, old.redaction_report,
        old.tokens, old.cost, old.created_at) then
      raise exception 'ai_transfer_intent_transition: what was sent cannot change' using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.ai_transfer_intent_transition() from public;
grant execute on function evidgate.ai_transfer_intent_transition() to evidgate_app;

drop trigger if exists ai_transfer_intent_transition on public.ai_transfer_intent;
create trigger ai_transfer_intent_transition
  before update on public.ai_transfer_intent
  for each row execute function evidgate.ai_transfer_intent_transition();

alter table public.ai_transfer_intent enable row level security;
alter table public.ai_transfer_intent force row level security;

drop policy if exists ai_transfer_intent_tenant on public.ai_transfer_intent;
create policy ai_transfer_intent_tenant on public.ai_transfer_intent
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists ai_transfer_intent_owner_backfill on public.ai_transfer_intent;
create policy ai_transfer_intent_owner_backfill on public.ai_transfer_intent
  for all to evidgate_owner using (true) with check (true);

revoke insert, update, delete on public.ai_transfer_intent from evidgate_app;
grant select on public.ai_transfer_intent to evidgate_app;
grant insert (id, org_id, project_id, incident_id, candidate_id, purpose, model, prompt_version, attempt, provider,
              optin_id, request_hash, redaction_report, tokens, cost)
  on public.ai_transfer_intent to evidgate_app;
grant update (call_id, resolved_at) on public.ai_transfer_intent to evidgate_app;
revoke all on public.ai_transfer_intent from evidgate_operator;
revoke all on public.ai_transfer_intent from evidgate_worker_sched;

create or replace function evidgate.stale_ai_transfer_intents(p_before timestamptz, p_limit integer)
returns table (org_id uuid, project_id uuid, id uuid)
language sql
stable
security definer
set search_path = ''
as $$
  select i.org_id, i.project_id, i.id
    from public.ai_transfer_intent i
   where i.resolved_at is null
     and i.created_at < least(p_before, now())
   order by i.created_at, i.id
   limit greatest(1, least(coalesce(p_limit, 1), 1000))
$$;

revoke all on function evidgate.stale_ai_transfer_intents(timestamptz, integer) from public;
grant execute on function evidgate.stale_ai_transfer_intents(timestamptz, integer) to evidgate_worker_sched;
