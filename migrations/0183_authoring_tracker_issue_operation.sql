-- 0183_authoring_tracker_issue_operation.sql
-- Why: a person may file one bug at the tracker from a failed result. The filing must happen at most once however
--   often it is asked and whatever the provider answers, and the connection may write only after a separate consent.
-- What: public.tracker_issue_operation (one filing, at most one live row per connection and source), the column grant
--   and rule that let tracker_connection.create_issue_enabled be set, the write intent of a consent, the permission
--   tracker:create_issue, and the unique key manual_result (org_id, project_id, id) the composite reference needs.
-- Order: after 0182; the migrator refuses a gap.
-- Lock: the unique index is built before it is attached (SHARE, then a brief ACCESS EXCLUSIVE with no scan);
--   manual_result, tracker_connection and tracker_oauth_state are small. The lock_timeout makes a blocked migration
--   fail instead of queueing.
-- Purge order for the owner erasure path: tracker_issue_operation before the tracker items, connections, manual
--   results, attempts, cases, memberships and project it names. The app role holds no DELETE.
-- Rollback: stop the routes, turn create_issue_enabled off (owner path), then drop the table and its function. The
--   new column, checks and permission rows may stay: nothing else reads them.
set local lock_timeout = '5s';

create unique index if not exists manual_result_org_project_id_key
  on public.manual_result (org_id, project_id, id);

do $$
begin
  if not exists (select 1 from pg_catalog.pg_constraint where conrelid = 'public.manual_result'::regclass and conname = 'manual_result_org_project_id_key') then
    alter table public.manual_result
      add constraint manual_result_org_project_id_key unique using index manual_result_org_project_id_key;
  end if;
end
$$;

-- A connection may write only while it is active and the provider really granted the write scope.
alter table public.tracker_connection drop constraint if exists tracker_connection_write_scope_check;
alter table public.tracker_connection add constraint tracker_connection_write_scope_check check (
  not create_issue_enabled
  or (state = 'active'
      and case provider when 'jira_cloud' then 'write:jira-work' else 'issues:create' end
          = any (string_to_array(granted_scopes, ' '))));

grant update (create_issue_enabled) on public.tracker_connection to evidgate_app;

-- A connection never changes its identity, never leaves `disconnected`, never returns to a live state with a
-- token, and keeps the first upstream handle it was given. A new connection starts live and read-only, and a
-- connection that stops being active stops writing.
create or replace function evidgate.tracker_connection_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.state <> 'active' or new.create_issue_enabled or new.disconnected_at is not null then
        raise exception 'tracker_connection_guard: a new connection is active and read-only'
          using errcode = '23514';
      end if;
      return new;
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.project_id is distinct from old.project_id
       or new.provider is distinct from old.provider
       or new.created_by_membership_id is distinct from old.created_by_membership_id
       or new.created_at is distinct from old.created_at then
      raise exception 'tracker_connection_guard: the identity of a connection is immutable'
        using errcode = '23514';
    end if;

    if old.state = 'disconnected' then
      raise exception 'tracker_connection_guard: a disconnected connection is terminal'
        using errcode = '23514';
    end if;

    if old.upstream_resource_id is not null
       and new.upstream_resource_id is distinct from old.upstream_resource_id then
      raise exception 'tracker_connection_guard: the upstream resource id is set once'
        using errcode = '23514';
    end if;

    if new.state <> 'active' then
      new.create_issue_enabled := false;
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.tracker_connection_guard() from public;
grant execute on function evidgate.tracker_connection_guard() to evidgate_app;

-- A write consent is bound to the one connection it upgrades.
alter table public.tracker_oauth_state add column if not exists connection_id uuid;

alter table public.tracker_oauth_state drop constraint if exists tracker_oauth_state_intent_check;
alter table public.tracker_oauth_state add constraint tracker_oauth_state_intent_check
  check (intent in ('read', 'write'));
alter table public.tracker_oauth_state drop constraint if exists tracker_oauth_state_connection_check;
alter table public.tracker_oauth_state add constraint tracker_oauth_state_connection_check
  check ((intent = 'write') = (connection_id is not null));
alter table public.tracker_oauth_state drop constraint if exists tracker_oauth_state_connection_fk;
alter table public.tracker_oauth_state add constraint tracker_oauth_state_connection_fk
  foreign key (org_id, project_id, connection_id)
  references public.tracker_connection (org_id, project_id, id);

create table if not exists public.tracker_issue_operation (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  connection_id uuid not null,
  provider text not null,
  requested_by_membership_id uuid not null,
  -- Exactly one source: a manual result, or one attempt of one execution. The case is kept for the link.
  manual_result_id uuid,
  manual_test_case_id uuid,
  run_id uuid,
  execution_key text,
  attempt_no integer,
  test_case_id uuid,
  -- The issue id we choose for a provider that accepts one (Linear wants a version 4 UUID).
  client_issue_id uuid not null,
  target_resource_id text not null,
  target_project_ref text,
  content_hash text not null,
  evidence_url text not null,
  state text not null default 'reserved',
  refusal_reason text,
  reserved_at timestamptz not null default now(),
  -- Set once, before the create request leaves; a row without it sent nothing.
  dispatched_at timestamptz,
  provider_issue_id text,
  issue_key text,
  tracker_item_id uuid,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint tracker_issue_operation_pkey primary key (id),
  constraint tracker_issue_operation_org_id_key unique (org_id, id),
  constraint tracker_issue_operation_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint tracker_issue_operation_connection_fk foreign key (org_id, project_id, connection_id)
    references public.tracker_connection (org_id, project_id, id),
  constraint tracker_issue_operation_membership_fk foreign key (org_id, requested_by_membership_id)
    references public.membership (org_id, id),
  constraint tracker_issue_operation_manual_result_fk foreign key (org_id, project_id, manual_result_id)
    references public.manual_result (org_id, project_id, id),
  constraint tracker_issue_operation_manual_case_fk foreign key (org_id, project_id, manual_test_case_id)
    references public.manual_test_case (org_id, project_id, id),
  constraint tracker_issue_operation_attempt_fk foreign key (org_id, run_id, execution_key, attempt_no)
    references public.case_attempt (org_id, run_id, execution_key, attempt_no),
  constraint tracker_issue_operation_test_case_fk foreign key (org_id, test_case_id)
    references public.test_case (org_id, id),
  constraint tracker_issue_operation_item_fk foreign key (org_id, project_id, tracker_item_id)
    references public.tracker_item (org_id, project_id, id),
  constraint tracker_issue_operation_provider_check check (provider in ('jira_cloud', 'linear')),
  constraint tracker_issue_operation_source_check check (
    (manual_result_id is not null and run_id is null and execution_key is null and attempt_no is null
       and test_case_id is null)
    or (manual_result_id is null and manual_test_case_id is null and run_id is not null
       and execution_key is not null and attempt_no is not null)),
  constraint tracker_issue_operation_state_check
    check (state in ('reserved', 'created', 'linked', 'link_failed', 'unknown', 'refused')),
  constraint tracker_issue_operation_refusal_check check (
    refusal_reason is null
    or refusal_reason in ('provider_refused', 'write_disabled', 'token_unavailable', 'preview_changed',
                          'source_not_failed')),
  constraint tracker_issue_operation_refused_check check ((state = 'refused') = (refusal_reason is not null)),
  constraint tracker_issue_operation_created_check check (
    (state in ('created', 'linked', 'link_failed'))
    = (provider_issue_id is not null and tracker_item_id is not null)),
  constraint tracker_issue_operation_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint tracker_issue_operation_target_check check (
    char_length(target_resource_id) between 1 and 200
    and (target_project_ref is null or char_length(target_project_ref) between 1 and 200)),
  constraint tracker_issue_operation_evidence_url_check
    check (char_length(evidence_url) <= 2048 and evidence_url ~ '^https://'),
  constraint tracker_issue_operation_provider_id_check
    check (provider_issue_id is null or char_length(provider_issue_id) between 1 and 200),
  constraint tracker_issue_operation_issue_key_check
    check (issue_key is null or char_length(issue_key) between 1 and 200)
);

-- One filing per connection and source; a refused one frees the source.
create unique index if not exists tracker_issue_operation_manual_source_uq
  on public.tracker_issue_operation (org_id, connection_id, manual_result_id)
  where manual_result_id is not null and state <> 'refused';
create unique index if not exists tracker_issue_operation_attempt_source_uq
  on public.tracker_issue_operation (org_id, connection_id, run_id, execution_key, attempt_no)
  where run_id is not null and state <> 'refused';

-- The lookups the composite keys need when those rows are purged, and the sync's "did we file this item" probe.
create index if not exists tracker_issue_operation_connection_idx
  on public.tracker_issue_operation (org_id, project_id, connection_id);
create index if not exists tracker_issue_operation_manual_result_idx
  on public.tracker_issue_operation (org_id, project_id, manual_result_id)
  where manual_result_id is not null;
create index if not exists tracker_issue_operation_attempt_idx
  on public.tracker_issue_operation (org_id, run_id, execution_key, attempt_no)
  where run_id is not null;
create index if not exists tracker_issue_operation_item_idx
  on public.tracker_issue_operation (org_id, project_id, tracker_item_id)
  where tracker_item_id is not null;

drop trigger if exists tracker_issue_operation_set_updated_at_and_version on public.tracker_issue_operation;
create trigger tracker_issue_operation_set_updated_at_and_version
  before update on public.tracker_issue_operation
  for each row execute function public.set_updated_at_and_version();

-- A filing starts reserved and unsent, only moves forward, and what was asked never changes.
create or replace function evidgate.tracker_issue_operation_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'INSERT' then
      if new.state <> 'reserved' or new.dispatched_at is not null or new.provider_issue_id is not null
         or new.issue_key is not null or new.tracker_item_id is not null then
        raise exception 'tracker_issue_operation_guard: a filing starts reserved and unsent'
          using errcode = '23514';
      end if;
      return new;
    end if;

    if (to_jsonb(new) - array['state', 'refusal_reason', 'dispatched_at', 'provider_issue_id', 'issue_key',
                              'tracker_item_id', 'updated_at', 'version'])
       is distinct from
       (to_jsonb(old) - array['state', 'refusal_reason', 'dispatched_at', 'provider_issue_id', 'issue_key',
                              'tracker_item_id', 'updated_at', 'version']) then
      raise exception 'tracker_issue_operation_guard: what was asked is immutable'
        using errcode = '23514';
    end if;

    if (old.dispatched_at is not null and new.dispatched_at is distinct from old.dispatched_at)
       or (old.provider_issue_id is not null and new.provider_issue_id is distinct from old.provider_issue_id)
       or (old.issue_key is not null and new.issue_key is distinct from old.issue_key)
       or (old.tracker_item_id is not null and new.tracker_item_id is distinct from old.tracker_item_id) then
      raise exception 'tracker_issue_operation_guard: each provider answer is set once'
        using errcode = '23514';
    end if;

    if new.state is distinct from old.state and not (
         (old.state = 'reserved' and new.state in ('created', 'refused', 'unknown'))
         or (old.state = 'unknown' and new.state in ('created', 'refused'))
         or (old.state = 'created' and new.state in ('linked', 'link_failed'))
         or (old.state = 'link_failed' and new.state = 'linked')) then
      raise exception 'tracker_issue_operation_guard: % cannot become %', old.state, new.state
        using errcode = '23514';
    end if;

    if old.state in ('linked', 'refused') then
      raise exception 'tracker_issue_operation_guard: a finished filing takes no change'
        using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.tracker_issue_operation_guard() from public;
grant execute on function evidgate.tracker_issue_operation_guard() to evidgate_app;

drop trigger if exists tracker_issue_operation_guard on public.tracker_issue_operation;
create trigger tracker_issue_operation_guard
  before insert or update on public.tracker_issue_operation
  for each row execute function evidgate.tracker_issue_operation_guard();

alter table public.tracker_issue_operation enable row level security;
alter table public.tracker_issue_operation force row level security;

drop policy if exists tracker_issue_operation_tenant on public.tracker_issue_operation;
create policy tracker_issue_operation_tenant on public.tracker_issue_operation
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists tracker_issue_operation_owner_backfill on public.tracker_issue_operation;
create policy tracker_issue_operation_owner_backfill on public.tracker_issue_operation
  for all to evidgate_owner using (true) with check (true);

revoke update, delete on public.tracker_issue_operation from evidgate_app;
grant select, insert on public.tracker_issue_operation to evidgate_app;
grant update (state, refusal_reason, dispatched_at, provider_issue_id, issue_key, tracker_item_id)
  on public.tracker_issue_operation to evidgate_app;
revoke all on public.tracker_issue_operation from evidgate_operator;
revoke all on public.tracker_issue_operation from evidgate_worker_sched;

do $seed$
declare
  permissions jsonb := '[
    {"code": "tracker:create_issue", "resource": "tracker", "action": "create_issue",
     "description": "File a bug in the connected tracker from a failed result: title, steps, expected, actual and an Evidgate link leave the platform (13.10.4).",
     "sensitive": false, "reserved": false, "tenant_assignable": true}
  ]'::jsonb;
begin
  insert into public.permission (code, resource, action, description, sensitive, reserved, tenant_assignable)
  select p.code, p.resource, p.action, p.description, p.sensitive, p.reserved, p.tenant_assignable
    from jsonb_to_recordset(permissions)
      as p(code text, resource text, action text, description text,
           sensitive boolean, reserved boolean, tenant_assignable boolean)
  on conflict (code) do nothing;

  insert into public.role_permission (id, org_id, role_id, permission_code)
  select uuidv7(), null, r.id, 'tracker:create_issue'
    from public.role r
   where r.org_id is null and r.code in ('qa_engineer', 'test_maintainer', 'tenant_admin')
  on conflict (role_id, permission_code) do nothing;
end
$seed$;
