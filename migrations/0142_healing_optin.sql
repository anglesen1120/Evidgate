-- 0142_healing_optin.sql
-- Why: no healing payload may reach an AI provider without the consent of two tenant admins, and a settled send is
--   recorded against that consent (the record is written after the send, not before it).
-- What: public.healing_optin (requested -> active | rejected | expired, active -> revoked),
--   public.cross_border_transfer_evidence (append-only, one row per sent attempt), healing_llm_call.optin_id and
--   request_hash, and the `blocked_no_optin` status.
-- Order: after 0141.
-- Lock: the ALTERs on healing_llm_call hold ACCESS EXCLUSIVE until the migrator commits; the table is the small attempt
--   ledger, and the lock_timeout makes a blocked migration fail instead of queueing.
-- Actors are user ids with no foreign key (the waiver posture): the record outlives a removed member, and a re-invited
--   member gets a new membership id, which would let one person pass as both admins.
-- Purge order for the owner erasure path: cross_border_transfer_evidence, then healing_llm_call, then healing_optin.
-- Rollback: drop the evidence table, then healing_llm_call_optin_fk and the two columns, re-add the status check without
--   blocked_no_optin (after recoding those rows), then drop healing_optin.
set local lock_timeout = '5s';

create table if not exists public.healing_optin (
  id uuid not null,
  org_id uuid not null,
  provider text not null,
  state text not null default 'requested',
  scope jsonb not null,
  requested_by uuid not null,
  requested_at timestamptz not null default now(),
  requested_expires_at timestamptz not null,
  approved_by uuid,
  approved_at timestamptz,
  test_data_only_acknowledged boolean not null default false,
  closed_by uuid,
  closed_at timestamptz,
  close_reason text,
  revoked_by uuid,
  revoked_at timestamptz,
  revoke_reason text,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint healing_optin_pkey primary key (id),
  constraint healing_optin_org_id_key unique (org_id, id),
  constraint healing_optin_org_fk foreign key (org_id) references public.organization (id),
  constraint healing_optin_provider_check
    check (char_length(provider) between 1 and 253 and provider = lower(provider)),
  constraint healing_optin_state_check
    check (state in ('requested', 'active', 'rejected', 'expired', 'revoked')),
  -- Exactly {"all": true} or {"projects": [1..100 ids]}; a CASE because AND does not guarantee evaluation order.
  constraint healing_optin_scope_check check (
    case
      when scope = '{"all": true}'::jsonb then true
      when jsonb_typeof(scope -> 'projects') = 'array'
        then jsonb_array_length(scope -> 'projects') between 1 and 100 and scope - 'projects' = '{}'::jsonb
      else false
    end),
  constraint healing_optin_window_check check (requested_expires_at > requested_at),
  -- The two-person rule, held by the database as well as the handler.
  constraint healing_optin_approver_check check (approved_by is null or approved_by <> requested_by),
  constraint healing_optin_approval_check check (
    state not in ('active', 'revoked')
    or (approved_by is not null and approved_at is not null and test_data_only_acknowledged)),
  constraint healing_optin_rejected_check check (
    state <> 'rejected' or (closed_by is not null and closed_at is not null and close_reason is not null)),
  constraint healing_optin_expired_check check (state <> 'expired' or closed_at is not null),
  constraint healing_optin_revoked_check check (
    state <> 'revoked' or (revoked_by is not null and revoked_at is not null and revoke_reason is not null)),
  constraint healing_optin_close_reason_check check (close_reason is null or char_length(close_reason) between 1 and 256),
  constraint healing_optin_revoke_reason_check
    check (revoke_reason is null or char_length(revoke_reason) between 1 and 256),
  constraint healing_optin_version_check check (version >= 1)
);

-- One live record per provider; every terminal state frees the provider for a new request.
create unique index if not exists healing_optin_live_key
  on public.healing_optin (org_id, provider)
  where state in ('requested', 'active');
create index if not exists healing_optin_requested_idx
  on public.healing_optin (org_id, requested_at, id);

drop trigger if exists healing_optin_set_updated_at_and_version on public.healing_optin;
create trigger healing_optin_set_updated_at_and_version
  before update on public.healing_optin
  for each row execute function public.set_updated_at_and_version();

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
       and (new.approved_by, new.approved_at, new.test_data_only_acknowledged)
       is distinct from (old.approved_by, old.approved_at, old.test_data_only_acknowledged) then
      raise exception 'healing_optin_transition: the approval of an active consent cannot change'
        using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.healing_optin_transition() from public;
grant execute on function evidgate.healing_optin_transition() to evidgate_app;

drop trigger if exists healing_optin_transition on public.healing_optin;
create trigger healing_optin_transition
  before update on public.healing_optin
  for each row execute function evidgate.healing_optin_transition();

alter table public.healing_optin enable row level security;
alter table public.healing_optin force row level security;

drop policy if exists healing_optin_app_tenant on public.healing_optin;
create policy healing_optin_app_tenant on public.healing_optin
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists healing_optin_owner_backfill on public.healing_optin;
create policy healing_optin_owner_backfill on public.healing_optin
  for all to evidgate_owner using (true) with check (true);

-- A request cannot be born approved: state and every decision column are outside the insert grant.
revoke insert, update, delete on public.healing_optin from evidgate_app;
grant select on public.healing_optin to evidgate_app;
grant insert (id, org_id, provider, scope, requested_by, requested_expires_at)
  on public.healing_optin to evidgate_app;
grant update (state, approved_by, approved_at, test_data_only_acknowledged, closed_by, closed_at, close_reason,
              revoked_by, revoked_at, revoke_reason)
  on public.healing_optin to evidgate_app;
revoke all on public.healing_optin from evidgate_operator;
revoke all on public.healing_optin from evidgate_worker_sched;

-- The attempt ledger: which consent a sent attempt used and the digest of what it sent.
alter table public.healing_llm_call add column if not exists optin_id uuid;
alter table public.healing_llm_call add column if not exists request_hash text;

alter table public.healing_llm_call drop constraint if exists healing_llm_call_optin_fk;
alter table public.healing_llm_call
  add constraint healing_llm_call_optin_fk
  foreign key (org_id, optin_id) references public.healing_optin (org_id, id) not valid;
alter table public.healing_llm_call validate constraint healing_llm_call_optin_fk;

create index if not exists healing_llm_call_optin_idx
  on public.healing_llm_call (org_id, optin_id)
  where optin_id is not null;

alter table public.healing_llm_call drop constraint if exists healing_llm_call_request_hash_check;
alter table public.healing_llm_call
  add constraint healing_llm_call_request_hash_check
  check (request_hash is null or request_hash ~ '^sha256:[0-9a-f]{64}$') not valid;
alter table public.healing_llm_call validate constraint healing_llm_call_request_hash_check;

alter table public.healing_llm_call drop constraint if exists healing_llm_call_status_check;
alter table public.healing_llm_call
  add constraint healing_llm_call_status_check
  check (status in ('ok', 'timeout', 'llm_schema_violation', 'budget_exceeded', 'error', 'blocked_leak',
                    'blocked_no_optin')) not valid;
alter table public.healing_llm_call validate constraint healing_llm_call_status_check;

-- A call refused for want of consent spent nothing and sent nothing.
alter table public.healing_llm_call drop constraint if exists healing_llm_call_no_optin_check;
alter table public.healing_llm_call
  add constraint healing_llm_call_no_optin_check
  check (status <> 'blocked_no_optin'
         or (tokens = 0 and cost = 0 and optin_id is null and request_hash is null)) not valid;
alter table public.healing_llm_call validate constraint healing_llm_call_no_optin_check;

grant insert (optin_id, request_hash) on public.healing_llm_call to evidgate_app;

-- The evidence names the project of its call, not merely a project of the same org.
create unique index if not exists healing_llm_call_org_project_id_uq
  on public.healing_llm_call (org_id, project_id, id);

create table if not exists public.cross_border_transfer_evidence (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  provider text not null,
  optin_id uuid not null,
  call_id uuid not null,
  redaction_report_hash text not null,
  data_categories text[] not null,
  created_at timestamptz not null default now(),
  -- 00 §7 convention columns, inert: no role may update a row.
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint cross_border_transfer_evidence_pkey primary key (id),
  constraint cross_border_transfer_evidence_org_id_key unique (org_id, id),
  constraint cross_border_transfer_evidence_call_key unique (org_id, call_id),
  constraint cross_border_transfer_evidence_project_fk
    foreign key (org_id, project_id) references public.project (org_id, id),
  constraint cross_border_transfer_evidence_optin_fk
    foreign key (org_id, optin_id) references public.healing_optin (org_id, id),
  constraint cross_border_transfer_evidence_call_fk
    foreign key (org_id, project_id, call_id) references public.healing_llm_call (org_id, project_id, id),
  constraint cross_border_transfer_evidence_provider_check check (char_length(provider) between 1 and 253),
  constraint cross_border_transfer_evidence_hash_check check (redaction_report_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint cross_border_transfer_evidence_categories_check check (cardinality(data_categories) between 1 and 8),
  constraint cross_border_transfer_evidence_version_check check (version >= 1)
);

create index if not exists cross_border_transfer_evidence_provider_idx
  on public.cross_border_transfer_evidence (org_id, provider, created_at, id);
create index if not exists cross_border_transfer_evidence_project_idx
  on public.cross_border_transfer_evidence (org_id, project_id);
create index if not exists cross_border_transfer_evidence_optin_idx
  on public.cross_border_transfer_evidence (org_id, optin_id);

drop trigger if exists cross_border_transfer_evidence_set_updated_at_and_version
  on public.cross_border_transfer_evidence;
create trigger cross_border_transfer_evidence_set_updated_at_and_version
  before update on public.cross_border_transfer_evidence
  for each row execute function public.set_updated_at_and_version();

create or replace function evidgate.cross_border_transfer_evidence_immutable() returns trigger
  language plpgsql
  as $$
  begin
    if tg_op = 'UPDATE' then
      raise exception 'cross_border_transfer_evidence_immutable: evidence is append-only (UPDATE)'
        using errcode = '23514';
    elsif current_user <> 'evidgate_owner' then
      raise exception 'cross_border_transfer_evidence_immutable: only the owner erasure path deletes evidence (DELETE)'
        using errcode = '23514';
    end if;
    return old;
  end
  $$;

revoke all on function evidgate.cross_border_transfer_evidence_immutable() from public;
grant execute on function evidgate.cross_border_transfer_evidence_immutable() to evidgate_app;

drop trigger if exists cross_border_transfer_evidence_immutable on public.cross_border_transfer_evidence;
create trigger cross_border_transfer_evidence_immutable
  before update or delete on public.cross_border_transfer_evidence
  for each row execute function evidgate.cross_border_transfer_evidence_immutable();

alter table public.cross_border_transfer_evidence enable row level security;
alter table public.cross_border_transfer_evidence force row level security;

drop policy if exists cross_border_transfer_evidence_app_tenant on public.cross_border_transfer_evidence;
create policy cross_border_transfer_evidence_app_tenant on public.cross_border_transfer_evidence
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists cross_border_transfer_evidence_owner_backfill on public.cross_border_transfer_evidence;
create policy cross_border_transfer_evidence_owner_backfill on public.cross_border_transfer_evidence
  for all to evidgate_owner using (true) with check (true);

revoke insert, update, delete on public.cross_border_transfer_evidence from evidgate_app;
grant select on public.cross_border_transfer_evidence to evidgate_app;
grant insert (id, org_id, project_id, provider, optin_id, call_id, redaction_report_hash, data_categories)
  on public.cross_border_transfer_evidence to evidgate_app;
revoke all on public.cross_border_transfer_evidence from evidgate_operator;
revoke all on public.cross_border_transfer_evidence from evidgate_worker_sched;
