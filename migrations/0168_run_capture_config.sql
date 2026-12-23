-- 0168_run_capture_config.sql
--
-- The capture configuration a run was created with, and what each producer declared about honouring it.
--
--   * `run.capture_config` is the exact `config.v1` document the create answered with. It is written once by the
--     insert: the app role holds no UPDATE grant on the column (0031 revoked table-level UPDATE). NULL means a run
--     created before this file; nothing is back-filled. Text, not jsonb, so the stored bytes are the served ones.
--   * `producer_slot.capture_control` is what the slot's registered capability declared: NULL until a capability
--     arrives, false for a producer that cannot honour the document. A false value never changes again.
--
-- LOCKS: both `add column` statements are nullable with no default; the validated CHECK scans public.run under
-- ACCESS EXCLUSIVE, and lock_timeout bounds how long a deploy waits to take it.

set local lock_timeout = '5s';

alter table public.run
  add column if not exists capture_config text,
  drop constraint if exists run_capture_config_size_check,
  add constraint run_capture_config_size_check
    check (capture_config is null or octet_length(capture_config) <= 131072);

alter table public.producer_slot
  add column if not exists capture_control boolean;

grant update (capture_control) on public.producer_slot to evidgate_app;

create or replace function evidgate.producer_slot_capture_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    -- Allowed: unknown -> either value, and true -> false. A declared "cannot honour" is permanent.
    if old.capture_control is not null
       and new.capture_control is distinct from old.capture_control
       and new.capture_control is distinct from false then
      raise exception 'producer_slot_capture_control_reverted: % -> %', old.capture_control, new.capture_control
        using errcode = '23514';
    end if;

    return new;
  end;
  $$;

revoke all on function evidgate.producer_slot_capture_guard() from public;

alter function evidgate.producer_slot_capture_guard() owner to evidgate_owner;

drop trigger if exists producer_slot_capture_guard_trg on public.producer_slot;
create trigger producer_slot_capture_guard_trg
  before update of capture_control on public.producer_slot
  for each row
  execute function evidgate.producer_slot_capture_guard();
