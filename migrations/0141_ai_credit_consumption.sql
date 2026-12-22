-- 0141_ai_credit_consumption.sql
--
-- Why: the consumption path of the AI credit log of 0135. A call reserves credit BEFORE the provider is
-- asked, settles it after, and a reaper gives back a reserve whose call never settled.
--
-- WHAT CHANGES FOR AN ENTRY.
--   * `project_id` (composite FK to `project (org_id, id)`, no cascade): a reserve, consume and refund each carry the
--     project of their call. The reserve defines the call identity: the `healing_llm_call` row is written only after the
--     provider answered and reuses the reserve's call id, so the 0135 FK from every call-bound entry to that table goes.
--   * One settlement per reserve. A call ends in exactly one `consume` (the actual cost, 0 < amount <= reserve) or one
--     `refund` (the whole reserve); never both. `released_micro` is the reserve a settlement releases: a consume gives
--     the whole hold back to the account and spends `amount_micro` of it, so unused credit returns to available at once.
--     A refund has amount = released. The self FK `(org, call, settles_kind, project, released_micro)` to the reserve's
--     `(org, call, kind, project, amount_micro)` makes a settlement without a reserve, for another project or for another
--     hold size, impossible, and the partial unique index `(org_id, call_id)` over consume/refund makes a second one
--     (the other kind included) impossible.
--   * Only a consume needs its call row: `consume_call_id` is a generated column that holds the call id of a consume and
--     is null otherwise, so its FK to `healing_llm_call` binds consumes alone. A refund (no provider answer) has no row.
--     The call row therefore cannot be erased before the consume that cost credit: purge deletes the entries first.
--
-- WHAT CHANGES FOR THE BALANCE. The account row is now a function of the log by construction:
--   grant   available +a                  reserve  available -a, reserved +a
--   refund  available +a, reserved -a     consume  available +(released - a), reserved -released
--   expire  available -a                  adjust   available +a (a may be negative)
-- An AFTER INSERT trigger on `ai_credit_entry` applies exactly that to the account (invoker rights; the row the writer
-- already holds locked). A guard trigger on `ai_credit_account` refuses a new account that starts with credit (unless
-- the owner creates it) and any UPDATE that moves `balance_micro` or `reserved_micro` outside that nested entry
-- trigger (`pg_trigger_depth() < 2`), for every role. The app role keeps its column UPDATE grant, because
-- `select ... for update` needs an UPDATE privilege; it can no longer use it to change a balance.
-- The migration recomputes every existing account from its entries before the guard exists.
--
-- REAPER SUPPORT. `evidgate.stale_ai_credit_reserves(p_before, p_limit)` lists reserves older than `p_before` (clamped
-- to now()) that no consume or refund settled, oldest first, at most 1000 per call. It is SECURITY DEFINER with an empty
-- `search_path`, owner-owned like `evidgate.roll_healing_llm_budget` (0107): the owner policies of the credit table
-- admit it. EXECUTE is `evidgate_worker_sched`'s alone. The partial index serves its `created_at` scan.
--
-- THE `ai_credit` METRIC LEAVES THREE TABLES. Credit is metered per entry in `usage_ledger_entry` only; it is never
-- priced, rolled up or quota-counted. `usage_rollup` and `quota_counter` rows for it (none are written; the rollup job
-- skips it) are deleted and their check re-added and validated. `usage_price` gets the narrowed check NOT VALID: it
-- binds every new row without a scan of rows no code could have written, and a stray old price row stays readable.
-- As in 0135, a widening or narrowing adds the new check, validates, drops the old one, then renames.
--
-- Existing data: a consume or refund keeps its reserve as its settlement target (released = the reserve amount) and
-- every entry takes the project of its call. A call that was settled twice under the 0135 rules would fail the
-- one-settlement index, loudly, and so stop the migration; the credit path has no production writer before this change.
--
-- Rollback (forward-only in production): drop the two triggers and their functions, the reaper function, the new
-- constraints/index/columns, and re-add `ai_credit_entry_call_fk`; the account rows keep the folded balances.

set local lock_timeout = '5s';

-- ---------------------------------------------------------------------------------------------------------------
-- (a) entry identity
-- ---------------------------------------------------------------------------------------------------------------

alter table public.ai_credit_entry add column if not exists project_id uuid;
alter table public.ai_credit_entry add column if not exists released_micro bigint;
alter table public.ai_credit_entry add column if not exists settles_kind text
  generated always as (case when kind in ('consume', 'refund') then 'reserve' end) stored;
alter table public.ai_credit_entry add column if not exists consume_call_id uuid
  generated always as (case when kind = 'consume' then call_id end) stored;

-- The append-only trigger refuses every UPDATE, so the one-time backfill steps around it inside this transaction.
alter table public.ai_credit_entry disable trigger ai_credit_entry_immutable;

update public.ai_credit_entry e
   set project_id = c.project_id
  from public.healing_llm_call c
 where e.project_id is null
   and e.call_id is not null
   and c.org_id = e.org_id
   and c.id = e.call_id;

update public.ai_credit_entry e
   set released_micro = r.amount_micro
  from public.ai_credit_entry r
 where e.kind in ('consume', 'refund')
   and e.released_micro is null
   and r.org_id = e.org_id
   and r.call_id = e.call_id
   and r.kind = 'reserve';

alter table public.ai_credit_entry enable trigger ai_credit_entry_immutable;

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_call_fk;

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_project_check;
alter table public.ai_credit_entry add constraint ai_credit_entry_project_check check (
  kind not in ('reserve', 'consume', 'refund') or project_id is not null);

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_released_check;
alter table public.ai_credit_entry add constraint ai_credit_entry_released_check check (
  case kind
    when 'consume' then released_micro is not null and amount_micro <= released_micro
    when 'refund' then released_micro is not null and amount_micro = released_micro
    else released_micro is null
  end);

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_project_fk;
alter table public.ai_credit_entry add constraint ai_credit_entry_project_fk
  foreign key (org_id, project_id) references public.project (org_id, id);

-- The key a settlement's self FK points at: the reserve's own (call, project, hold size).
alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_settle_target_key;
alter table public.ai_credit_entry add constraint ai_credit_entry_settle_target_key
  unique (org_id, call_id, kind, project_id, amount_micro);

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_settles_reserve_fk;
alter table public.ai_credit_entry add constraint ai_credit_entry_settles_reserve_fk
  foreign key (org_id, call_id, settles_kind, project_id, released_micro)
  references public.ai_credit_entry (org_id, call_id, kind, project_id, amount_micro);

alter table public.ai_credit_entry drop constraint if exists ai_credit_entry_consume_call_fk;
alter table public.ai_credit_entry add constraint ai_credit_entry_consume_call_fk
  foreign key (org_id, consume_call_id) references public.healing_llm_call (org_id, id);

-- One settlement per call, of either kind: a reserve is spent or given back, never both.
create unique index if not exists ai_credit_entry_call_settlement_key
  on public.ai_credit_entry (org_id, call_id) where kind in ('consume', 'refund');

-- The reaper's scan: open reserves, oldest first. The composite FKs above are served by the unique keys.
create index if not exists ai_credit_entry_reserve_created_idx
  on public.ai_credit_entry (created_at, id) where kind = 'reserve';

-- The project side of the composite FK (a project purge looks its entries up through it).
create index if not exists ai_credit_entry_project_idx
  on public.ai_credit_entry (org_id, project_id) where project_id is not null;

-- ---------------------------------------------------------------------------------------------------------------
-- (b) the balance is the fold of the entries
-- ---------------------------------------------------------------------------------------------------------------

-- Existing accounts take the balance their entries fold to, before the guard below exists.
with fold as (
  select a.id as account_id,
         coalesce(sum(case e.kind
                        when 'grant' then e.amount_micro
                        when 'adjust' then e.amount_micro
                        when 'refund' then e.amount_micro
                        when 'reserve' then -e.amount_micro
                        when 'expire' then -e.amount_micro
                        when 'consume' then e.released_micro - e.amount_micro
                      end::numeric), 0) as available,
         coalesce(sum(case e.kind
                        when 'reserve' then e.amount_micro
                        when 'refund' then -e.released_micro
                        when 'consume' then -e.released_micro
                        else 0
                      end::numeric), 0) as reserved
    from public.ai_credit_account a
    left join public.ai_credit_entry e on e.org_id = a.org_id and e.account_id = a.id
   group by a.id)
update public.ai_credit_account a
   set balance_micro = f.available::bigint,
       reserved_micro = f.reserved::bigint
  from fold f
 where f.account_id = a.id
   and (a.balance_micro, a.reserved_micro) is distinct from (f.available::bigint, f.reserved::bigint);

create or replace function evidgate.ai_credit_entry_apply() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  declare
    v_available bigint;
    v_reserved bigint;
  begin
    case new.kind
      when 'grant' then v_available := new.amount_micro; v_reserved := 0;
      when 'adjust' then v_available := new.amount_micro; v_reserved := 0;
      when 'expire' then v_available := -new.amount_micro; v_reserved := 0;
      when 'reserve' then v_available := -new.amount_micro; v_reserved := new.amount_micro;
      when 'refund' then v_available := new.amount_micro; v_reserved := -new.released_micro;
      when 'consume' then v_available := new.released_micro - new.amount_micro; v_reserved := -new.released_micro;
    end case;

    update public.ai_credit_account
       set balance_micro = balance_micro + v_available,
           reserved_micro = reserved_micro + v_reserved
     where org_id = new.org_id and id = new.account_id;

    if not found then
      raise exception 'ai_credit_entry_apply: the account of the entry is not visible' using errcode = '23503';
    end if;

    return null;
  end
  $$;

revoke all on function evidgate.ai_credit_entry_apply() from public;
grant execute on function evidgate.ai_credit_entry_apply() to evidgate_app;

drop trigger if exists ai_credit_entry_apply on public.ai_credit_entry;
create trigger ai_credit_entry_apply
  after insert on public.ai_credit_entry
  for each row execute function evidgate.ai_credit_entry_apply();

create or replace function evidgate.ai_credit_account_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if (new.balance_micro <> 0 or new.reserved_micro <> 0) and current_user <> 'evidgate_owner' then
        raise exception 'ai_credit_account_guard: an account starts empty; credit arrives through an entry (INSERT)'
          using errcode = '23514';
      end if;
    elsif (new.balance_micro, new.reserved_micro) is distinct from (old.balance_micro, old.reserved_micro)
      and pg_trigger_depth() < 2 then
      raise exception 'ai_credit_account_guard: the balance changes only through an entry (UPDATE)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.ai_credit_account_guard() from public;
grant execute on function evidgate.ai_credit_account_guard() to evidgate_app;

drop trigger if exists ai_credit_account_guard on public.ai_credit_account;
create trigger ai_credit_account_guard
  before insert or update on public.ai_credit_account
  for each row execute function evidgate.ai_credit_account_guard();

-- ---------------------------------------------------------------------------------------------------------------
-- (c) the reaper's read
-- ---------------------------------------------------------------------------------------------------------------

create or replace function evidgate.stale_ai_credit_reserves(p_before timestamptz, p_limit integer)
returns table (org_id uuid, project_id uuid, call_id uuid, amount_micro bigint)
language sql
stable
security definer
set search_path = ''
as $$
  select r.org_id, r.project_id, r.call_id, r.amount_micro
    from public.ai_credit_entry r
   where r.kind = 'reserve'
     and r.created_at < least(p_before, now())
     and not exists (
       select 1
         from public.ai_credit_entry s
        where s.org_id = r.org_id and s.call_id = r.call_id and s.kind in ('consume', 'refund'))
   order by r.created_at, r.id
   limit greatest(1, least(coalesce(p_limit, 1), 1000))
$$;

-- lint: audit-deferred ai-credit-reaper-read evidgate.stale_ai_credit_reserves
-- Read only, ids and amounts, worker role only, across orgs, so no tenant owns a per-call row; the refund it
-- leads to writes its own ledger entry.
revoke all on function evidgate.stale_ai_credit_reserves(timestamptz, integer) from public;
grant execute on function evidgate.stale_ai_credit_reserves(timestamptz, integer) to evidgate_worker_sched;

-- ---------------------------------------------------------------------------------------------------------------
-- (d) `ai_credit` is a ledger metric only
-- ---------------------------------------------------------------------------------------------------------------

delete from public.usage_rollup where metric = 'ai_credit';
delete from public.quota_counter where metric = 'ai_credit';

alter table public.usage_rollup add constraint usage_rollup_metric_check_v3 check (
  metric in ('results', 'artifact_gb_month', 'egress_gb', 'ai_tokens', 'support_hours', 'runner_minutes', 'device_minutes')) not valid;
alter table public.usage_rollup validate constraint usage_rollup_metric_check_v3;
alter table public.usage_rollup drop constraint usage_rollup_metric_check;
alter table public.usage_rollup rename constraint usage_rollup_metric_check_v3 to usage_rollup_metric_check;

alter table public.quota_counter add constraint quota_counter_metric_check_v3 check (
  metric in ('results', 'artifact_gb_month', 'egress_gb', 'ai_tokens', 'support_hours', 'runner_minutes', 'device_minutes')) not valid;
alter table public.quota_counter validate constraint quota_counter_metric_check_v3;
alter table public.quota_counter drop constraint quota_counter_metric_check;
alter table public.quota_counter rename constraint quota_counter_metric_check_v3 to quota_counter_metric_check;

alter table public.usage_price add constraint usage_price_metric_check_v3 check (
  metric in ('results', 'artifact_gb_month', 'egress_gb', 'ai_tokens', 'support_hours', 'runner_minutes', 'device_minutes')) not valid;
alter table public.usage_price drop constraint usage_price_metric_check;
alter table public.usage_price rename constraint usage_price_metric_check_v3 to usage_price_metric_check;
