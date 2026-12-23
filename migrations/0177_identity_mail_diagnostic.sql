-- 0177_identity_mail_diagnostic.sql
-- Why: staff need to know that the live mail sender accepts a message, and every publish of the sign-in or mail
--   settings must show a sign-in from the last fifteen minutes, with or without a secret.
-- What: public.mail_diagnostic (platform scope, one row per test send, no address and no provider text); the
--   evidgate.mail_diagnostic_request|view|read|finish definers; evidgate.platform_setting_publish re-created with one
--   wider sign-in condition.
-- Rate: at most 3 requests per rolling hour for the whole platform; the count and the insert run under one advisory
--   lock, so parallel requests cannot pass it.
-- Grants (no runtime role holds a table privilege):
--   | Role                   | Functions (evidgate schema)                       |
--   | ---------------------- | ------------------------------------------------- |
--   | evidgate_operator_auth | mail_diagnostic_request, mail_diagnostic_view,    |
--   |                        | platform_setting_publish (kept)                   |
--   | evidgate_app           | mail_diagnostic_read, mail_diagnostic_finish      |
-- Retention: none; the rate caps the table at 72 rows a day and no row holds personal data.
-- Order: after 0171 and its siblings; the migrator refuses a gap in the numbering.
-- Lock: a new table and new functions lock nothing existing; create or replace of the publish function takes no
--   table lock; lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: drop the four functions and the guard, drop public.mail_diagnostic, and create or replace
--   evidgate.platform_setting_publish from 0162 (the narrower condition).
set local lock_timeout = '5s';

create table if not exists public.mail_diagnostic (
  id uuid not null default uuidv7(),
  group_name text not null default 'mail.provider',
  revision_id uuid not null,
  requested_by uuid not null,
  state text not null default 'queued',
  failure_code text,
  created_at timestamptz not null default now(),
  finished_at timestamptz,
  constraint mail_diagnostic_pkey primary key (id),
  constraint mail_diagnostic_group_check check (group_name = 'mail.provider'),
  -- Group-bound: the row names a revision of the mail settings and nothing else.
  constraint mail_diagnostic_revision_fkey
    foreign key (group_name, revision_id) references public.platform_setting_revision (group_name, id),
  constraint mail_diagnostic_requested_by_fkey foreign key (requested_by) references public.platform_operator (id),
  constraint mail_diagnostic_state_check check (state in ('queued', 'provider_accepted', 'failed', 'suppressed')),
  constraint mail_diagnostic_failure_code_check check (failure_code is null or failure_code ~ '^[a-z0-9_]{1,64}$'),
  constraint mail_diagnostic_shape_check check (
    (state = 'queued' and finished_at is null and failure_code is null)
    or (state = 'provider_accepted' and finished_at is not null and failure_code is null)
    or (state in ('failed', 'suppressed') and finished_at is not null and failure_code is not null)),
  constraint mail_diagnostic_finished_check check (finished_at is null or finished_at >= created_at)
);

create index if not exists mail_diagnostic_created_idx on public.mail_diagnostic (created_at);

-- A queued row ends once; an ended row never changes; nothing is deleted.
create or replace function evidgate.mail_diagnostic_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      raise exception 'mail_diagnostic rows are never deleted' using errcode = '23514';
    end if;
    if old.state <> 'queued' then
      raise exception 'mail_diagnostic_terminal: a % row is immutable', old.state using errcode = '23514';
    end if;
    if new.state = 'queued'
       or (new.id, new.group_name, new.revision_id, new.requested_by, new.created_at)
          is distinct from (old.id, old.group_name, old.revision_id, old.requested_by, old.created_at) then
      raise exception 'mail_diagnostic_transition: a queued row only moves to an end state' using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.mail_diagnostic_guard() from public;

drop trigger if exists mail_diagnostic_guard on public.mail_diagnostic;
create trigger mail_diagnostic_guard
  before update or delete on public.mail_diagnostic
  for each row execute function evidgate.mail_diagnostic_guard();

alter table public.mail_diagnostic enable row level security;
alter table public.mail_diagnostic force row level security;

drop policy if exists mail_diagnostic_owner_backfill on public.mail_diagnostic;
create policy mail_diagnostic_owner_backfill on public.mail_diagnostic
  to evidgate_owner using (true) with check (true);

-- 0001's default privileges hand the app and operator roles rights on every new table.
revoke all on public.mail_diagnostic
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- Admits one test send: a live session with a recent sign-in, over the mail revision the caller saw, inside the
-- platform's hourly budget. The row, its task and the audit row commit together. Outcomes: queued,
-- unauthenticated, sign_in_required, stale (revision_id is the current one) and rate_limited.
create or replace function evidgate.mail_diagnostic_request(
  p_token_hashes bytea[],
  p_revision uuid,
  p_queue text,
  p_request_id text)
returns table (outcome text, diagnostic_id uuid, revision_id uuid, retry_after_seconds integer)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_current uuid;
  v_id uuid := pg_catalog.uuidv7();
  v_recent integer;
  v_oldest timestamptz;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'a mail test is not writable inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::uuid, null::integer;
    return;
  end if;

  if not evidgate.operator_signed_in_recently(p_token_hashes) then
    return query select 'sign_in_required'::text, null::uuid, null::uuid, null::integer;
    return;
  end if;

  select c.revision_id into v_current
    from public.platform_setting_current c
   where c.group_name = 'mail.provider';
  if v_current is null or p_revision is null or v_current <> p_revision then
    return query select 'stale'::text, null::uuid, v_current, null::integer;
    return;
  end if;

  perform pg_catalog.pg_advisory_xact_lock(
    pg_catalog.hashtext('mail_diagnostic'), pg_catalog.hashtext('platform'));
  select pg_catalog.count(*), pg_catalog.min(d.created_at)
    into v_recent, v_oldest
    from public.mail_diagnostic d
   where d.created_at > now() - interval '1 hour';
  if v_recent >= 3 then
    return query select 'rate_limited'::text, null::uuid, null::uuid,
      greatest(1, pg_catalog.ceil(extract(epoch from (v_oldest + interval '1 hour' - now())))::integer);
    return;
  end if;

  insert into public.mail_diagnostic (id, revision_id, requested_by) values (v_id, v_current, v_operator);
  insert into public.task (id, org_id, queue, task_type, payload, idempotency_key)
  values (pg_catalog.uuidv7(), null, p_queue, 'mail.diagnostic.send',
          pg_catalog.jsonb_build_object('diagnostic_id', v_id), 'mail.diagnostic:' || v_id::text);
  insert into public.platform_operator_audit (actor, action, operator_id, setting_group, setting_revision_id, request_id)
  values (v_operator, 'mail.diagnostic.request', v_operator, 'mail.provider', v_current, p_request_id);

  return query select 'queued'::text, v_id, v_current, null::integer;
end
$$;

-- One test send for a signed-in operator; nothing of the recipient or the provider is stored to show.
-- A test whose task ran out of attempts never ends its own row, so it reads as failed until the task is replayed.
-- The task is written with the row, so a missing one was swept after it was given up.
create or replace function evidgate.mail_diagnostic_view(p_token_hashes bytea[], p_id uuid)
returns table (
  diagnostic_id uuid, revision_id uuid, state text, failure_code text, created_at timestamptz, finished_at timestamptz)
language sql
stable
security definer
set search_path = ''
as $$
  select d.id, d.revision_id,
         case when d.state = 'queued' and (t.id is null or t.state = 'dead_letter') then 'failed' else d.state end,
         case when d.state = 'queued' and (t.id is null or t.state = 'dead_letter') then 'attempts_exhausted' else d.failure_code end,
         d.created_at, d.finished_at
    from public.mail_diagnostic d
    left join public.task t on t.idempotency_key = 'mail.diagnostic:' || d.id::text
   where d.id = p_id
     and evidgate.operator_session_holder(p_token_hashes) is not null
$$;

-- What the worker needs before it sends: the revision the test was asked under and whether it still waits.
create or replace function evidgate.mail_diagnostic_read(p_id uuid)
returns table (revision_id uuid, state text)
language sql
stable
security definer
set search_path = ''
as $$
  select d.revision_id, d.state from public.mail_diagnostic d where d.id = p_id
$$;

-- Ends a waiting test once; false when it had already ended, so a redelivered task changes nothing.
create or replace function evidgate.mail_diagnostic_finish(p_id uuid, p_state text, p_failure_code text)
returns boolean
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_rows integer;
begin
  update public.mail_diagnostic d
     set state = p_state, failure_code = p_failure_code, finished_at = now()
   where d.id = p_id and d.state = 'queued';
  get diagnostics v_rows = row_count;
  return v_rows = 1;
end
$$;

-- Widens the 0162 body by one condition: these two groups need the recent sign-in on every publish, not only
-- when a secret changes. Everything else is as it was.
create or replace function evidgate.platform_setting_publish(
  p_token_hashes bytea[],
  p_group text,
  p_expected_revision uuid,
  p_revision_id uuid,
  p_schema_version integer,
  p_values jsonb,
  p_hash text,
  p_request_id text)
returns table (outcome text, revision_id uuid, seq bigint, created_at timestamptz, actor_id uuid)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
#variable_conflict use_column
declare
  v_operator uuid;
  v_current uuid;
  v_previous public.platform_setting_revision;
  v_changed text[];
  v_slot text;
  v_version uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'platform settings are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return query select 'unauthenticated'::text, null::uuid, null::bigint, null::timestamptz, null::uuid;
    return;
  end if;

  select c.revision_id into v_current
    from public.platform_setting_current c
   where c.group_name = p_group
     for update;
  if v_current is null then
    return query select 'unknown_group'::text, null::uuid, null::bigint, null::timestamptz, null::uuid;
    return;
  end if;

  if v_current is distinct from (p_expected_revision) then
    return query select 'stale'::text, v_current, null::bigint, null::timestamptz, null::uuid;
    return;
  end if;

  select r.* into v_previous
    from public.platform_setting_revision r
   where r.group_name = p_group and r.id = v_current;

  if exists (
    select 1 from pg_catalog.jsonb_object_keys(coalesce(v_previous.new_values -> 'secrets', '{}'::jsonb)) k
     where not coalesce(p_values -> 'secrets', '{}'::jsonb) ? k) then
    raise exception 'a publish cannot drop a secret slot' using errcode = '23514';
  end if;

  select coalesce(pg_catalog.array_agg(n.key order by n.key), '{}') into v_changed
    from pg_catalog.jsonb_each_text(coalesce(p_values -> 'secrets', '{}'::jsonb)) n
   where n.value is distinct from (v_previous.new_values -> 'secrets' ->> n.key);

  if (pg_catalog.cardinality(v_changed) > 0 or p_group in ('signin.magic_link', 'mail.provider')) and not exists (
    select 1 from public.platform_operator_session s
     where s.token_hash = any (p_token_hashes) and s.revoked_at is null
       and s.operator_id = v_operator and s.created_at >= now() - interval '15 minutes') then
    return query select 'sign_in_required'::text, v_current, null::bigint, null::timestamptz, null::uuid;
    return;
  end if;

  foreach v_slot in array v_changed loop
    v_version := (p_values -> 'secrets' ->> v_slot)::uuid;
    perform 1 from public.platform_secret_version v
     where v.id = v_version and v.group_name = p_group and v.slot = v_slot and v.state = 'staged'
       for update;
    if not found then
      return query select 'secret_unavailable'::text, v_current, null::bigint, null::timestamptz, null::uuid;
      return;
    end if;
  end loop;

  foreach v_slot in array v_changed loop
    update public.platform_secret_version v
       set state = 'superseded', superseded_at = now()
     where v.group_name = p_group and v.slot = v_slot and v.state = 'active';
    update public.platform_secret_version v
       set state = 'active', activated_at = now()
     where v.id = (p_values -> 'secrets' ->> v_slot)::uuid;
  end loop;

  insert into public.platform_setting_revision
    (id, group_name, seq, predecessor_id, schema_version, previous_values, new_values, previous_hash, new_hash,
     changed_secrets, actor_type, actor_id, request_id, created_at)
  values
    (p_revision_id, p_group, v_previous.seq + 1, v_previous.id, p_schema_version, v_previous.new_values, p_values,
     v_previous.new_hash, p_hash, v_changed, 'platform_operator', v_operator, p_request_id, now());

  insert into public.platform_operator_audit (actor, action, operator_id, setting_group, setting_revision_id)
  values (v_operator, 'platform_setting.publish', v_operator, p_group, p_revision_id);

  update public.platform_setting_current c set revision_id = p_revision_id where c.group_name = p_group;

  insert into public.platform_setting_notice (group_name, revision_id) values (p_group, p_revision_id);

  -- The committed revision, so the caller answers from it instead of reading a pointer that may have moved.
  return query select 'published'::text, p_revision_id, v_previous.seq + 1, now(), v_operator;
end
$$;

revoke all on function
  evidgate.mail_diagnostic_request(bytea[], uuid, text, text),
  evidgate.mail_diagnostic_view(bytea[], uuid),
  evidgate.mail_diagnostic_read(uuid),
  evidgate.mail_diagnostic_finish(uuid, text, text),
  evidgate.platform_setting_publish(bytea[], text, uuid, uuid, integer, jsonb, text, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- One statement per function: scripts/check-rls.py judges each grant's recipients.
grant execute on function evidgate.mail_diagnostic_request(bytea[], uuid, text, text) to evidgate_operator_auth;
grant execute on function evidgate.mail_diagnostic_view(bytea[], uuid) to evidgate_operator_auth;
grant execute on function evidgate.mail_diagnostic_read(uuid) to evidgate_app;
grant execute on function evidgate.mail_diagnostic_finish(uuid, text, text) to evidgate_app;
grant execute on function evidgate.platform_setting_publish(bytea[], text, uuid, uuid, integer, jsonb, text, text)
  to evidgate_operator_auth;

-- lint: audit-deferred read-only evidgate.mail_diagnostic_view, evidgate.mail_diagnostic_read
-- lint: audit-deferred diagnostic-row-is-the-record evidgate.mail_diagnostic_finish
