-- 0143_tracker_sync.sql
-- Why: a connection has to be synced again after its first import: on request and once a day, one run at a time,
--   resumable after an interruption, and able to say which cached items left the selection.
-- What: public.tracker_sync (one row per connection: the stored selection, the run claim, the scan checkpoint and the
--   last result), tracker_item.selection_hash (which selection last saw the item), the token refresh claim on
--   tracker_connection, and two SECURITY DEFINER functions for the platform sweep: the due connections and the
--   removal of consent states that are long expired.
-- Order: after 0142; the migrator refuses a gap.
-- Lock: one new table, one nullable column on tracker_item and two on tracker_connection (no rewrite), one index on
--   tracker_oauth_state. lock_timeout is 5 s.
-- Purge order for the owner erasure path: tracker_sync goes before tracker_connection.
-- Rollback: drop the two functions, then public.tracker_sync and evidgate.tracker_sync_guard(), then the added
--   columns and the index. Items marked removed keep their mark.
set local lock_timeout = '5s';

create table if not exists public.tracker_sync (
  -- The surrogate tenant key every table carries as a composite-FK target; the row's identity is its connection.
  id uuid not null default gen_random_uuid(),
  org_id uuid not null,
  project_id uuid not null,
  connection_id uuid not null,
  -- What the connection was last imported with: resource, query and references, as the import request names them.
  selection jsonb not null,
  selection_hash text not null,
  -- The run claim: the one run that may write for this connection until the lease ends.
  run_id uuid,
  run_state text not null default 'idle',
  run_trigger text,
  lease_until timestamptz,
  next_sync_at timestamptz not null,
  -- The checkpoint of a scan an earlier run did not finish. A null start means no scan is in progress.
  scan_started_at timestamptz,
  scan_cursor text,
  scan_pending jsonb not null default '[]'::jsonb,
  scan_counts jsonb not null default '{}'::jsonb,
  last_finished_at timestamptz,
  last_completed_at timestamptz,
  last_outcome text,
  -- A fixed vocabulary of safe categories; never provider text.
  last_reason text,
  last_counts jsonb not null default '{}'::jsonb,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint tracker_sync_pkey primary key (org_id, connection_id),
  constraint tracker_sync_org_id_key unique (org_id, id),
  constraint tracker_sync_connection_fk foreign key (org_id, project_id, connection_id)
    references public.tracker_connection (org_id, project_id, id),
  constraint tracker_sync_selection_check
    check (jsonb_typeof(selection) = 'object' and octet_length(selection::text) <= 16384),
  constraint tracker_sync_selection_hash_check check (selection_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint tracker_sync_run_state_check check (run_state in ('idle', 'queued', 'running')),
  constraint tracker_sync_run_trigger_check check (run_trigger in ('manual', 'scheduled')),
  -- An idle row holds no claim; a queued or running one holds all of it.
  constraint tracker_sync_claim_check check (
    (run_state = 'idle') = (run_id is null)
    and (run_state = 'idle') = (run_trigger is null)
    and (run_state = 'idle') = (lease_until is null)),
  constraint tracker_sync_scan_check check (
    scan_started_at is not null or scan_cursor is null),
  constraint tracker_sync_scan_cursor_check check (scan_cursor is null or char_length(scan_cursor) between 1 and 4096),
  constraint tracker_sync_scan_pending_check
    check (jsonb_typeof(scan_pending) = 'array' and octet_length(scan_pending::text) <= 2097152),
  constraint tracker_sync_counts_check check (
    jsonb_typeof(scan_counts) = 'object' and jsonb_typeof(last_counts) = 'object'
    and octet_length(scan_counts::text) <= 1024 and octet_length(last_counts::text) <= 1024),
  constraint tracker_sync_outcome_check check (last_outcome in ('completed', 'partial', 'failed')),
  constraint tracker_sync_reason_check check (last_reason ~ '^[a-z_]{1,40}$')
);

-- The sweep's due scan, in due order.
create index if not exists tracker_sync_due_idx
  on public.tracker_sync (next_sync_at, connection_id);

drop trigger if exists tracker_sync_set_updated_at_and_version on public.tracker_sync;
create trigger tracker_sync_set_updated_at_and_version
  before update on public.tracker_sync
  for each row execute function public.set_updated_at_and_version();

-- A run is queued before it runs, and a running claim never changes hands without being queued again. Which run may
-- replace a live claim is the claim statement's condition, not this guard's.
create or replace function evidgate.tracker_sync_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.run_state <> 'idle' then
        raise exception 'tracker_sync_guard: a new row is idle' using errcode = '23514';
      end if;
      return new;
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.project_id is distinct from old.project_id
       or new.connection_id is distinct from old.connection_id
       or new.created_at is distinct from old.created_at then
      raise exception 'tracker_sync_guard: the identity of a sync row is immutable' using errcode = '23514';
    end if;

    if new.run_state = 'running'
       and (old.run_state = 'idle' or new.run_id is distinct from old.run_id) then
      raise exception 'tracker_sync_guard: a run is queued before it runs' using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.tracker_sync_guard() from public;
grant execute on function evidgate.tracker_sync_guard() to evidgate_app;

drop trigger if exists tracker_sync_guard on public.tracker_sync;
create trigger tracker_sync_guard
  before insert or update on public.tracker_sync
  for each row execute function evidgate.tracker_sync_guard();

alter table public.tracker_sync enable row level security;
alter table public.tracker_sync force row level security;

drop policy if exists tracker_sync_tenant on public.tracker_sync;
create policy tracker_sync_tenant on public.tracker_sync
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists tracker_sync_owner_backfill on public.tracker_sync;
create policy tracker_sync_owner_backfill on public.tracker_sync
  for all to evidgate_owner using (true) with check (true);

revoke update, delete on public.tracker_sync from evidgate_app;
grant select, insert on public.tracker_sync to evidgate_app;
grant update (selection, selection_hash, run_id, run_state, run_trigger, lease_until, next_sync_at,
              scan_started_at, scan_cursor, scan_pending, scan_counts,
              last_finished_at, last_completed_at, last_outcome, last_reason, last_counts)
  on public.tracker_sync to evidgate_app;
revoke all on public.tracker_sync from evidgate_operator;
revoke all on public.tracker_sync from evidgate_worker_sched;

-- Which selection last saw the item. Only items the current selection has seen can be marked removed by its scan.
alter table public.tracker_item add column if not exists selection_hash text;
alter table public.tracker_item drop constraint if exists tracker_item_selection_hash_check;
alter table public.tracker_item add constraint tracker_item_selection_hash_check
  check (selection_hash ~ '^sha256:[0-9a-f]{64}$');
grant update (selection_hash) on public.tracker_item to evidgate_app;

-- One token refresh at a time per connection: the claim is taken under the row lock, the provider call runs outside
-- any transaction, and only the claim holder stores the new pair.
alter table public.tracker_connection add column if not exists refresh_claim_id uuid;
alter table public.tracker_connection add column if not exists refresh_claim_until timestamptz;
grant update (refresh_claim_id, refresh_claim_until) on public.tracker_connection to evidgate_app;

create index if not exists tracker_oauth_state_expiry_idx
  on public.tracker_oauth_state (expires_at);

-- The platform sweep's two reads across tenants. Due connections: live ones whose next sync time has passed and whose
-- row holds no live claim, as one keyset page. It answers ids and the due time only.
create or replace function evidgate.tracker_sync_due(p_after_at timestamptz, p_after_id uuid, p_limit integer)
  returns table (org_id uuid, project_id uuid, connection_id uuid, due_at timestamptz)
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select s.org_id, s.project_id, s.connection_id, s.next_sync_at
      from public.tracker_sync s
      join public.tracker_connection c
        on c.org_id = s.org_id and c.project_id = s.project_id and c.id = s.connection_id
     where s.next_sync_at <= now()
       and c.state = 'active'
       and (s.run_state = 'idle' or s.lease_until <= now())
       and (p_after_at is null or (s.next_sync_at, s.connection_id) > (p_after_at, p_after_id))
     order by s.next_sync_at, s.connection_id
     limit least(greatest(coalesce(p_limit, 100), 1), 1000)
  $$;

-- Consent states a day past their expiry, whatever their end: none of them can be taken again.
create or replace function evidgate.tracker_consent_sweep(p_limit integer) returns integer
  language sql
  volatile
  security definer
  set search_path = ''
  as $$
    with gone as (
      delete from public.tracker_oauth_state
       where id in (
               select id
                 from public.tracker_oauth_state
                where expires_at <= now() - interval '1 day'
                order by expires_at
                limit least(greatest(coalesce(p_limit, 500), 1), 5000)
                  for update skip locked)
      returning 1)
    select count(*)::integer from gone
  $$;

-- lint: audit-deferred platform-retention evidgate.tracker_sync_due, evidgate.tracker_consent_sweep
-- The due probe changes nothing. The consent sweep removes inert rows of every org at once: an expired state holds
-- no connection and no usable verifier, so there is no org action to record.
revoke all on function evidgate.tracker_sync_due(timestamptz, uuid, integer) from public;
grant execute on function evidgate.tracker_sync_due(timestamptz, uuid, integer) to evidgate_worker_sched;

revoke all on function evidgate.tracker_consent_sweep(integer) from public;
grant execute on function evidgate.tracker_consent_sweep(integer) to evidgate_worker_sched;
