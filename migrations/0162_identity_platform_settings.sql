-- 0162_identity_platform_settings.sql
--
-- Platform settings that staff change live: immutable revisions, one current pointer per group, a durable change
-- notice and a versioned store for secret slots. Groups, fields and validation are registered in application code;
-- the database holds the history and enforces that a pointer only ever names a revision of its own group.
--
-- THE MATRIX (no role appears with a privilege it is not listed with). No runtime role holds any privilege on the
-- four tables; every path is a SECURITY DEFINER function, one grant per statement.
--
--   | Role                   | Functions (evidgate schema)                                                        |
--   | ---------------------- | ---------------------------------------------------------------------------------- |
--   | evidgate_operator_auth | platform_setting_bootstrap, _publish, _view, _history, platform_secret_stage       |
--   | evidgate_app           | platform_setting_effective, platform_secret_read                                   |
--   | evidgate_worker_sched  | platform_secret_retire_unused                                                      |
--
-- The staff functions derive the operator from the hashes of a live session, never from an argument. The writer
-- credential cannot read a secret back and the consumer role cannot read history or change anything. A secret
-- column holds ciphertext under the application's shared key ring only; retiring a version erases it.
--
-- LOCKS. New tables lock nothing existing. `alter table public.platform_operator_audit` takes ACCESS EXCLUSIVE for a
-- catalogue change, one CHECK scan and one index build over a table that holds one row per operator act.
--
-- ROLLBACK (application first): drop the eight functions below, the tables platform_setting_notice,
-- platform_setting_current, platform_secret_version and platform_setting_revision with their guard functions, the
-- platform_operator_audit_setting_publish_uq index, the platform_operator_audit_setting_* constraints and the two
-- columns added here, and the four `platform` lines in contracts/rls-exceptions.txt. Published values are lost and
-- every consumer is back on its configuration value.
set local lock_timeout = '5s';

create table if not exists public.platform_setting_revision (
  id uuid not null,
  group_name text not null,
  seq bigint not null,
  predecessor_id uuid,
  schema_version integer not null,
  previous_values jsonb,
  new_values jsonb not null,
  previous_hash text,
  new_hash text not null,
  changed_secrets text[] not null default '{}',
  actor_type text not null,
  actor_id uuid,
  request_id text,
  created_at timestamptz not null default clock_timestamp(),
  constraint platform_setting_revision_pkey primary key (id),
  constraint platform_setting_revision_group_id_uq unique (group_name, id),
  constraint platform_setting_revision_group_seq_uq unique (group_name, seq),
  constraint platform_setting_revision_predecessor_fkey
    foreign key (group_name, predecessor_id) references public.platform_setting_revision (group_name, id),
  constraint platform_setting_revision_actor_fkey foreign key (actor_id) references public.platform_operator (id),
  constraint platform_setting_revision_group_check check (group_name ~ '^[a-z][a-z0-9_.]{0,63}$'),
  constraint platform_setting_revision_first_check check (seq >= 1 and (seq = 1) = (predecessor_id is null)),
  constraint platform_setting_revision_actor_check check (
    (actor_type = 'system' and actor_id is null) or (actor_type = 'platform_operator' and actor_id is not null)),
  constraint platform_setting_revision_values_check check (
    jsonb_typeof(new_values) = 'object' and octet_length(new_values::text) <= 16384),
  constraint platform_setting_revision_hash_check check (new_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint platform_setting_revision_request_check check (char_length(request_id) <= 128)
);

create table if not exists public.platform_setting_current (
  group_name text not null,
  revision_id uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint platform_setting_current_pkey primary key (group_name),
  -- Group-bound: a pointer can never name another group's revision.
  constraint platform_setting_current_revision_fkey
    foreign key (group_name, revision_id) references public.platform_setting_revision (group_name, id)
);

create table if not exists public.platform_setting_notice (
  id uuid not null default uuidv7(),
  group_name text not null,
  revision_id uuid not null,
  created_at timestamptz not null default now(),
  constraint platform_setting_notice_pkey primary key (id),
  constraint platform_setting_notice_revision_uq unique (group_name, revision_id),
  constraint platform_setting_notice_revision_fkey
    foreign key (group_name, revision_id) references public.platform_setting_revision (group_name, id)
);

create table if not exists public.platform_secret_version (
  id uuid not null,
  group_name text not null,
  slot text not null,
  ciphertext bytea,
  state text not null default 'staged',
  staged_by uuid not null,
  activated_at timestamptz,
  superseded_at timestamptz,
  retired_at timestamptz,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint platform_secret_version_pkey primary key (id),
  constraint platform_secret_version_operator_fkey foreign key (staged_by) references public.platform_operator (id),
  constraint platform_secret_version_group_check check (group_name ~ '^[a-z][a-z0-9_.]{0,63}$'),
  constraint platform_secret_version_slot_check check (slot ~ '^[a-z][a-z0-9_]{0,63}$'),
  constraint platform_secret_version_state_check check (state in ('staged', 'active', 'superseded', 'retired')),
  constraint platform_secret_version_erased_check check ((state = 'retired') = (ciphertext is null)),
  constraint platform_secret_version_size_check check (octet_length(ciphertext) between 1 and 32768)
);

create unique index if not exists platform_secret_version_active_uq
  on public.platform_secret_version (group_name, slot) where state = 'active';

create or replace function evidgate.platform_setting_append_only() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    raise exception '% is append-only: % is refused', tg_table_name, tg_op using errcode = '23514';
  end
  $$;

-- A version only moves forward and keeps its identity; its ciphertext is only ever erased.
create or replace function evidgate.platform_secret_version_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE'
       or new.id <> old.id or new.group_name <> old.group_name or new.slot <> old.slot
       or new.staged_by <> old.staged_by
       or (new.ciphertext is distinct from old.ciphertext and new.ciphertext is not null)
       or (new.state <> old.state and (old.state, new.state) not in (
             ('staged', 'active'), ('staged', 'retired'), ('active', 'superseded'), ('superseded', 'retired'))) then
      raise exception 'platform_secret_version refuses this change' using errcode = '23514';
    end if;
    return new;
  end
  $$;

-- The wake-up half of the durable notice: delivered only when the publishing transaction commits, and it carries
-- the group name alone, so a listener can do nothing with it but re-read the pointer.
create or replace function evidgate.platform_setting_notify() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    perform pg_catalog.pg_notify('evidgate_platform_setting', new.group_name);
    return new;
  end
  $$;

revoke all on function
  evidgate.platform_setting_append_only(),
  evidgate.platform_secret_version_guard(),
  evidgate.platform_setting_notify()
  from public;

drop trigger if exists platform_setting_revision_append_only on public.platform_setting_revision;
create trigger platform_setting_revision_append_only
  before update or delete on public.platform_setting_revision
  for each row execute function evidgate.platform_setting_append_only();

drop trigger if exists platform_setting_notice_append_only on public.platform_setting_notice;
create trigger platform_setting_notice_append_only
  before update or delete on public.platform_setting_notice
  for each row execute function evidgate.platform_setting_append_only();

drop trigger if exists platform_setting_notice_notify on public.platform_setting_notice;
create trigger platform_setting_notice_notify
  after insert on public.platform_setting_notice
  for each row execute function evidgate.platform_setting_notify();

drop trigger if exists platform_secret_version_guard on public.platform_secret_version;
create trigger platform_secret_version_guard
  before update or delete on public.platform_secret_version
  for each row execute function evidgate.platform_secret_version_guard();

drop trigger if exists platform_setting_current_set_updated_at_and_version on public.platform_setting_current;
create trigger platform_setting_current_set_updated_at_and_version
  before update on public.platform_setting_current
  for each row execute function public.set_updated_at_and_version();

drop trigger if exists platform_secret_version_set_updated_at_and_version on public.platform_secret_version;
create trigger platform_secret_version_set_updated_at_and_version
  before update on public.platform_secret_version
  for each row execute function public.set_updated_at_and_version();

alter table public.platform_setting_revision enable row level security;
alter table public.platform_setting_revision force row level security;
alter table public.platform_setting_current enable row level security;
alter table public.platform_setting_current force row level security;
alter table public.platform_setting_notice enable row level security;
alter table public.platform_setting_notice force row level security;
alter table public.platform_secret_version enable row level security;
alter table public.platform_secret_version force row level security;

drop policy if exists platform_setting_revision_owner on public.platform_setting_revision;
create policy platform_setting_revision_owner on public.platform_setting_revision
  to evidgate_owner using (true) with check (true);
drop policy if exists platform_setting_current_owner on public.platform_setting_current;
create policy platform_setting_current_owner on public.platform_setting_current
  to evidgate_owner using (true) with check (true);
drop policy if exists platform_setting_notice_owner on public.platform_setting_notice;
create policy platform_setting_notice_owner on public.platform_setting_notice
  to evidgate_owner using (true) with check (true);
drop policy if exists platform_secret_version_owner on public.platform_secret_version;
create policy platform_secret_version_owner on public.platform_secret_version
  to evidgate_owner using (true) with check (true);

-- 0001's default privileges hand the app and operator roles rights on every new table.
revoke all on public.platform_setting_revision, public.platform_setting_current,
  public.platform_setting_notice, public.platform_secret_version
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

alter table public.platform_operator_audit
  add column if not exists setting_group text,
  add column if not exists setting_revision_id uuid,
  drop constraint if exists platform_operator_audit_setting_columns_check,
  drop constraint if exists platform_operator_audit_setting_publish_check,
  drop constraint if exists platform_operator_audit_setting_revision_fkey,
  add constraint platform_operator_audit_setting_columns_check
    check (action not like 'platform\_setting.%' or (setting_group is not null and operator_id is not null)),
  add constraint platform_operator_audit_setting_publish_check
    check (action <> 'platform_setting.publish' or setting_revision_id is not null),
  add constraint platform_operator_audit_setting_revision_fkey
    foreign key (setting_group, setting_revision_id)
    references public.platform_setting_revision (group_name, id);

-- Exactly one publish event per revision.
create unique index if not exists platform_operator_audit_setting_publish_uq
  on public.platform_operator_audit (setting_revision_id) where action = 'platform_setting.publish';

-- Creates the first revision of a group from the value the host is configured with; a group that already has a
-- pointer is left alone, and the advisory lock makes concurrent first reads produce one revision.
create or replace function evidgate.platform_setting_bootstrap(
  p_token_hashes bytea[],
  p_group text,
  p_schema_version integer,
  p_values jsonb,
  p_hash text,
  p_request_id text)
returns text
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
  v_id uuid := pg_catalog.uuidv7();
begin
  if evidgate.current_org_id() is not null then
    raise exception 'platform settings are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return 'unauthenticated';
  end if;

  perform pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtext('platform_setting'), pg_catalog.hashtext(p_group));
  if exists (select 1 from public.platform_setting_current c where c.group_name = p_group) then
    return 'exists';
  end if;

  insert into public.platform_setting_revision
    (id, group_name, seq, schema_version, new_values, new_hash, actor_type, request_id)
  values (v_id, p_group, 1, p_schema_version, p_values, p_hash, 'system', p_request_id);
  insert into public.platform_setting_current (group_name, revision_id) values (p_group, v_id);
  insert into public.platform_operator_audit (actor, action, operator_id, setting_group, setting_revision_id)
  values (v_operator, 'platform_setting.bootstrap', v_operator, p_group, v_id);
  return 'created';
end
$$;

-- Stores one staged secret version. It needs a sign-in no older than fifteen minutes, like the publish that
-- activates it.
create or replace function evidgate.platform_secret_stage(
  p_token_hashes bytea[],
  p_group text,
  p_slot text,
  p_version_id uuid,
  p_ciphertext bytea)
returns text
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_operator uuid;
begin
  if evidgate.current_org_id() is not null then
    raise exception 'platform secrets are not writable inside a tenant transaction' using errcode = '23514';
  end if;

  v_operator := evidgate.operator_session_holder(p_token_hashes);
  if v_operator is null then
    return 'unauthenticated';
  end if;

  if not exists (
    select 1 from public.platform_operator_session s
     where s.token_hash = any (p_token_hashes) and s.revoked_at is null
       and s.operator_id = v_operator and s.created_at >= now() - interval '15 minutes') then
    return 'sign_in_required';
  end if;

  insert into public.platform_secret_version (id, group_name, slot, ciphertext, staged_by)
  values (p_version_id, p_group, p_slot, p_ciphertext, v_operator);
  insert into public.platform_operator_audit (actor, action, operator_id, setting_group)
  values (v_operator, 'platform_setting.secret.stage', v_operator, p_group);
  return 'staged';
end
$$;

-- One transaction: revision, secret version states, audit, pointer and notice. The pointer row is locked before
-- the expected revision is compared, so of two publishes from one revision exactly one wins.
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

  if pg_catalog.cardinality(v_changed) > 0 and not exists (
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

-- The current revision of one group for a signed-in operator, with when each active secret was last rotated.
create or replace function evidgate.platform_setting_view(p_token_hashes bytea[], p_group text)
returns table (
  revision_id uuid, seq bigint, schema_version integer, new_values jsonb, actor_type text, actor_id uuid,
  request_id text, created_at timestamptz, secret_rotated jsonb)
language sql
stable
security definer
set search_path = ''
as $$
  select r.id, r.seq, r.schema_version, r.new_values, r.actor_type, r.actor_id, r.request_id, r.created_at,
         (select coalesce(pg_catalog.jsonb_object_agg(v.slot, v.activated_at), '{}'::jsonb)
            from public.platform_secret_version v
           where v.group_name = p_group and v.state = 'active')
    from public.platform_setting_current c
    join public.platform_setting_revision r on r.group_name = c.group_name and r.id = c.revision_id
   where c.group_name = p_group
     and evidgate.operator_session_holder(p_token_hashes) is not null
$$;

-- History, newest first; `p_before_id` is the last revision of the previous page.
create or replace function evidgate.platform_setting_history(
  p_token_hashes bytea[], p_group text, p_before_id uuid, p_limit integer)
returns table (
  revision_id uuid, seq bigint, predecessor_id uuid, schema_version integer, previous_values jsonb,
  new_values jsonb, previous_hash text, new_hash text, changed_secrets text[], actor_type text, actor_id uuid,
  request_id text, created_at timestamptz)
language sql
stable
security definer
set search_path = ''
as $$
  select r.id, r.seq, r.predecessor_id, r.schema_version, r.previous_values, r.new_values, r.previous_hash,
         r.new_hash, r.changed_secrets, r.actor_type, r.actor_id, r.request_id, r.created_at
    from public.platform_setting_revision r
   where r.group_name = p_group
     and evidgate.operator_session_holder(p_token_hashes) is not null
     and (p_before_id is null or r.seq < (
           select b.seq from public.platform_setting_revision b
            where b.group_name = p_group and b.id = p_before_id))
   order by r.seq desc
   limit least(greatest(coalesce(p_limit, 1), 1), 201)
$$;

-- A consumer's read: the current values and secret version ids, never history. The first revision's values come
-- along so a host can tell that its configuration was edited after it stopped being read.
create or replace function evidgate.platform_setting_effective(p_group text)
returns table (
  revision_id uuid, seq bigint, schema_version integer, new_values jsonb, first_values jsonb,
  created_at timestamptz)
language sql
stable
security definer
set search_path = ''
as $$
  select r.id, r.seq, r.schema_version, r.new_values, f.new_values, r.created_at
    from public.platform_setting_current c
    join public.platform_setting_revision r on r.group_name = c.group_name and r.id = c.revision_id
    join public.platform_setting_revision f on f.group_name = c.group_name and f.seq = 1
   where c.group_name = p_group
$$;

-- The ciphertext of one version that a publish has activated; a staged or retired version is never served.
create or replace function evidgate.platform_secret_read(p_group text, p_slot text, p_version_id uuid)
returns bytea
language sql
stable
security definer
set search_path = ''
as $$
  select v.ciphertext
    from public.platform_secret_version v
   where v.id = p_version_id and v.group_name = p_group and v.slot = p_slot
     and v.state in ('active', 'superseded')
$$;

-- Erases versions nothing will use again: a staged one that no publish took, or a superseded one that in-flight
-- work has had an hour to finish with. A version the current revision names is never touched.
create or replace function evidgate.platform_secret_retire_unused(p_limit integer)
returns integer
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_limit integer := least(greatest(coalesce(p_limit, 1), 1), 1000);
  v_count integer;
begin
  with due as (
    select v.id
      from public.platform_secret_version v
     where ((v.state = 'staged' and v.created_at < now() - interval '1 hour')
         or (v.state = 'superseded' and v.superseded_at < now() - interval '1 hour'))
       and not exists (
             select 1
               from public.platform_setting_current c
               join public.platform_setting_revision r on r.group_name = c.group_name and r.id = c.revision_id
              where c.group_name = v.group_name and r.new_values -> 'secrets' ->> v.slot = v.id::text)
     order by v.created_at
     limit v_limit
       for update skip locked)
  update public.platform_secret_version v
     set state = 'retired', ciphertext = null, retired_at = now()
    from due
   where v.id = due.id;
  get diagnostics v_count = row_count;

  if v_count > 0 then
    insert into public.platform_sweep_audit (actor, action, removed, batch_limit, budget_exhausted)
    values ('evidgate_worker_sched', 'platform_secret.retire', v_count, v_limit, false);
  end if;
  return v_count;
end
$$;

revoke all on function
  evidgate.platform_setting_bootstrap(bytea[], text, integer, jsonb, text, text),
  evidgate.platform_secret_stage(bytea[], text, text, uuid, bytea),
  evidgate.platform_setting_publish(bytea[], text, uuid, uuid, integer, jsonb, text, text),
  evidgate.platform_setting_view(bytea[], text),
  evidgate.platform_setting_history(bytea[], text, uuid, integer),
  evidgate.platform_setting_effective(text),
  evidgate.platform_secret_read(text, text, uuid),
  evidgate.platform_secret_retire_unused(integer)
  from public, evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched,
       evidgate_platform_operator, evidgate_operator_auth;

-- One statement per function: scripts/check-rls.py judges each grant's recipients.
grant execute on function evidgate.platform_setting_bootstrap(bytea[], text, integer, jsonb, text, text)
  to evidgate_operator_auth;
grant execute on function evidgate.platform_secret_stage(bytea[], text, text, uuid, bytea)
  to evidgate_operator_auth;
grant execute on function evidgate.platform_setting_publish(bytea[], text, uuid, uuid, integer, jsonb, text, text)
  to evidgate_operator_auth;
grant execute on function evidgate.platform_setting_view(bytea[], text) to evidgate_operator_auth;
grant execute on function evidgate.platform_setting_history(bytea[], text, uuid, integer) to evidgate_operator_auth;
grant execute on function evidgate.platform_setting_effective(text) to evidgate_app;
grant execute on function evidgate.platform_secret_read(text, text, uuid) to evidgate_app;
grant execute on function evidgate.platform_secret_retire_unused(integer) to evidgate_worker_sched;

-- lint: audit-deferred read-only evidgate.platform_setting_view, evidgate.platform_setting_history, evidgate.platform_setting_effective, evidgate.platform_secret_read
