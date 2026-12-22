-- 0145_authoring_role_profiles.sql
--
-- WHY: a role profile is the reviewed style and scope guidance a generation is written under (who
-- the author is, in which language, for which output kind). Like the project AI settings of 0064 it
-- must be reproducible: each save appends one immutable version addressed by a content hash, so a
-- result produced yesterday can still name the profile document it was produced from after the
-- profile is edited or retired today. Nothing is ever overwritten in place.
--
-- SHAPE (four tables):
--   * `role_prompt_template`  platform seed catalogue, no `org_id`: one row per (seed code, seed
--                             version, output kind, locale). It ships EMPTY; the reviewed seed
--                             texts arrive in a later migration. Select-only for the app role.
--   * `role_profile`          one identity per custom profile, project-scoped. A profile cloned
--                             from a seed records the seed it copied; the copied defaults are a
--                             snapshot, not a live reference.
--   * `role_profile_version`  one row per saved version (1, 2, ...). `retired` is a typed column,
--                             not mutable JSON; the canonical hash covers {content, retired}.
--   * `role_profile_use`      the profile and version a generation was pinned to, by custom
--                             version or by direct seed. The app role holds SELECT only: its
--                             writer, and the foreign key to the AI call it names, arrive together.
--
-- MATCH FULL on the seed-copy key of `role_profile`: either every member is null (a profile written
-- from scratch) or every member names an existing catalogue row. There is deliberately no unique
-- constraint on `content_hash`: a revert is expressible as a new version carrying an older document.
-- `role_profile_use` names its target through one of two composite keys and the exclusive CHECK
-- admits exactly one: a custom version (project-scoped, so a use row cannot cross projects or
-- tenants) or a catalogue row pinned by its version and hash.
--
-- RLS: ENABLE + FORCE on all four tables and an explicit policy per role. The tenant tables carry the
-- org policy, narrowed to the connection's project when `evidgate.project_id` is set, in USING and
-- WITH CHECK. The catalogue carries a read-everything policy plus one denial per write command for
-- the app role. Every table carries a permissive `evidgate_owner` policy: FORCE applies to the table
-- owner too, and the owner policy is what the owner-run erasure sweeps and the foreign-key checks
-- (which run as the referenced table's owner) read through.
--
-- APPEND-ONLY: one guard trigger function refuses UPDATE for every role and DELETE for every role
-- except `evidgate_owner`, with 23514, on all four tables. UPDATE has no exception because history is
-- never rewritten; the DELETE exception is the owner's retention and erasure path, which removes use
-- rows first, then versions, then identities (23503 otherwise), and never a shared catalogue row a
-- profile or a run still names. No guard is disabled to make a sweep work.
--
-- GRANTS: the app role holds SELECT on the catalogue, SELECT + INSERT on identities and versions and
-- SELECT on use rows. Operator and sweep roles hold nothing on the tenant tables.
--
-- Idempotent in the shape the migration contract allows: `create table if not exists`,
-- `drop ... if exists`, `create or replace`.

set local lock_timeout = '5s';

create table if not exists public.role_prompt_template (
  id uuid not null,
  seed_code text not null,
  seed_version integer not null,
  output_kind text not null,
  locale text not null,
  body text not null,
  profile_defaults jsonb not null,
  content_hash text not null,
  provenance text not null,
  created_at timestamptz not null default now(),
  constraint role_prompt_template_pkey primary key (id),
  constraint role_prompt_template_key unique (seed_code, seed_version, output_kind, locale),
  constraint role_prompt_template_pin_key unique (id, seed_version, content_hash),
  constraint role_prompt_template_code_check check (seed_code ~ '^[a-z][a-z0-9_-]{1,31}$'),
  constraint role_prompt_template_version_check check (seed_version >= 1),
  constraint role_prompt_template_kind_check check (output_kind in ('checklist', 'test_case')),
  constraint role_prompt_template_locale_check check (locale in ('vi', 'en')),
  constraint role_prompt_template_body_check check (char_length(body) between 1 and 16384),
  -- A clone copies `profile_defaults` into version 1 of a profile, so it is capped like a version.
  constraint role_prompt_template_defaults_check
    check (jsonb_typeof(profile_defaults) = 'object' and octet_length(profile_defaults::text) <= 16384),
  constraint role_prompt_template_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint role_prompt_template_provenance_check check (char_length(provenance) between 1 and 500)
);

create table if not exists public.role_profile (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  seed_code text,
  seed_version integer,
  seed_output_kind text,
  seed_locale text,
  created_at timestamptz not null default now(),
  constraint role_profile_pkey primary key (id),
  constraint role_profile_org_id_key unique (org_id, id),
  constraint role_profile_project_id_key unique (org_id, project_id, id),
  constraint role_profile_project_fk
    foreign key (org_id, project_id) references public.project (org_id, id),
  constraint role_profile_seed_fk
    foreign key (seed_code, seed_version, seed_output_kind, seed_locale)
    references public.role_prompt_template (seed_code, seed_version, output_kind, locale) match full
);

create table if not exists public.role_profile_version (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  profile_id uuid not null,
  version_no integer not null,
  content jsonb not null,
  retired boolean not null default false,
  content_hash text not null,
  author_membership_id uuid not null,
  reason text,
  created_at timestamptz not null default now(),
  constraint role_profile_version_pkey primary key (id),
  constraint role_profile_version_org_id_key unique (org_id, id),
  constraint role_profile_version_key unique (org_id, project_id, profile_id, version_no),
  constraint role_profile_version_pin_key unique (org_id, project_id, profile_id, version_no, content_hash),
  constraint role_profile_version_profile_fk
    foreign key (org_id, project_id, profile_id) references public.role_profile (org_id, project_id, id),
  constraint role_profile_version_author_fk
    foreign key (org_id, author_membership_id) references public.membership (org_id, id),
  constraint role_profile_version_no_check check (version_no >= 1),
  constraint role_profile_version_content_check
    check (jsonb_typeof(content) = 'object' and octet_length(content::text) <= 16384),
  constraint role_profile_version_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint role_profile_version_reason_check check (reason is null or char_length(reason) between 1 and 500)
);

create table if not exists public.role_profile_use (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  ai_run_id uuid not null,
  profile_id uuid not null,
  version_no integer not null,
  content_hash text not null,
  source text not null,
  custom_profile_id uuid,
  seed_template_id uuid,
  run_note text,
  run_note_hash text not null,
  created_at timestamptz not null default now(),
  constraint role_profile_use_pkey primary key (id),
  constraint role_profile_use_org_id_key unique (org_id, id),
  constraint role_profile_use_run_key unique (org_id, ai_run_id),
  constraint role_profile_use_project_fk
    foreign key (org_id, project_id) references public.project (org_id, id),
  constraint role_profile_use_version_fk
    foreign key (org_id, project_id, custom_profile_id, version_no, content_hash)
    references public.role_profile_version (org_id, project_id, profile_id, version_no, content_hash),
  constraint role_profile_use_seed_fk
    foreign key (seed_template_id, version_no, content_hash)
    references public.role_prompt_template (id, seed_version, content_hash),
  constraint role_profile_use_version_no_check check (version_no >= 1),
  constraint role_profile_use_hash_check check (content_hash ~ '^sha256:[0-9a-f]{64}$'),
  constraint role_profile_use_source_check check (source in ('seed', 'custom')),
  constraint role_profile_use_note_check check (run_note is null or char_length(run_note) <= 500),
  -- `run_note_hash` is the sha256 content address of `run_note`, never an arbitrary token.
  constraint role_profile_use_note_hash_check check (run_note_hash ~ '^sha256:[0-9a-f]{64}$'),
  -- Exactly one backing key, and it is the externally visible `profile_id`. `is not null` is load-bearing:
  -- without it a null member yields UNKNOWN and PostgreSQL accepts UNKNOWN.
  constraint role_profile_use_source_target_check check (
    (source = 'custom' and custom_profile_id is not null and custom_profile_id = profile_id
      and seed_template_id is null)
    or (source = 'seed' and seed_template_id is not null and seed_template_id = profile_id
      and custom_profile_id is null))
);

-- The list reads a project newest first by (created_at, id). The head read and the version
-- timeline walk `version_no`, which `role_profile_version_key` already serves backwards.
create index if not exists role_profile_list_idx
  on public.role_profile (org_id, project_id, created_at desc, id desc);
create index if not exists role_profile_use_project_idx
  on public.role_profile_use (org_id, project_id, created_at, id);

-- Append-only guard shared by the four tables: history is never rewritten, and only the owner role
-- may remove a row (retention and erasure run as the owner).
create or replace function evidgate.role_profile_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'UPDATE' then
      raise exception 'role_profile_immutable: % is append-only (UPDATE)', tg_table_name
        using errcode = '23514';
    end if;
    if current_user <> 'evidgate_owner' then
      raise exception 'role_profile_immutable: only the owner role may delete from % (DELETE)', tg_table_name
        using errcode = '23514';
    end if;
    return old;
  end
  $$;

revoke all on function evidgate.role_profile_immutable() from public;
grant execute on function evidgate.role_profile_immutable() to evidgate_app;

drop trigger if exists role_prompt_template_immutable on public.role_prompt_template;
create trigger role_prompt_template_immutable
  before update or delete on public.role_prompt_template
  for each row execute function evidgate.role_profile_immutable();

drop trigger if exists role_profile_immutable on public.role_profile;
create trigger role_profile_immutable
  before update or delete on public.role_profile
  for each row execute function evidgate.role_profile_immutable();

drop trigger if exists role_profile_version_immutable on public.role_profile_version;
create trigger role_profile_version_immutable
  before update or delete on public.role_profile_version
  for each row execute function evidgate.role_profile_immutable();

drop trigger if exists role_profile_use_immutable on public.role_profile_use;
create trigger role_profile_use_immutable
  before update or delete on public.role_profile_use
  for each row execute function evidgate.role_profile_immutable();

-- RLS: tenant tables.
alter table public.role_profile enable row level security;
alter table public.role_profile force row level security;
alter table public.role_profile_version enable row level security;
alter table public.role_profile_version force row level security;
alter table public.role_profile_use enable row level security;
alter table public.role_profile_use force row level security;

-- A connection scoped to one project (a project-scoped credential) sees that project only; an
-- unset project setting leaves the org as the sole boundary.
drop policy if exists role_profile_app_tenant on public.role_profile;
create policy role_profile_app_tenant on public.role_profile
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists role_profile_owner_backfill on public.role_profile;
create policy role_profile_owner_backfill on public.role_profile
  for all
  to evidgate_owner
  using (true)
  with check (true);

drop policy if exists role_profile_version_app_tenant on public.role_profile_version;
create policy role_profile_version_app_tenant on public.role_profile_version
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists role_profile_version_owner_backfill on public.role_profile_version;
create policy role_profile_version_owner_backfill on public.role_profile_version
  for all
  to evidgate_owner
  using (true)
  with check (true);

drop policy if exists role_profile_use_app_tenant on public.role_profile_use;
create policy role_profile_use_app_tenant on public.role_profile_use
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists role_profile_use_owner_backfill on public.role_profile_use;
create policy role_profile_use_owner_backfill on public.role_profile_use
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first.
revoke all on public.role_profile from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select, insert on public.role_profile to evidgate_app;

revoke all on public.role_profile_version from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select, insert on public.role_profile_version to evidgate_app;

revoke all on public.role_profile_use from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select on public.role_profile_use to evidgate_app;

-- RLS: the catalogue.
alter table public.role_prompt_template enable row level security;
alter table public.role_prompt_template force row level security;

drop policy if exists role_prompt_template_app_read on public.role_prompt_template;
create policy role_prompt_template_app_read on public.role_prompt_template
  for select
  to evidgate_app
  using (true);

-- One denial per write command: a `for all ... using (true) with check (false)` policy would leave
-- DELETE permitted, because its USING clause also governs DELETE.
drop policy if exists role_prompt_template_app_insert_denied on public.role_prompt_template;
create policy role_prompt_template_app_insert_denied on public.role_prompt_template
  for insert
  to evidgate_app
  with check (false);

drop policy if exists role_prompt_template_app_update_denied on public.role_prompt_template;
create policy role_prompt_template_app_update_denied on public.role_prompt_template
  for update
  to evidgate_app
  using (false)
  with check (false);

drop policy if exists role_prompt_template_app_delete_denied on public.role_prompt_template;
create policy role_prompt_template_app_delete_denied on public.role_prompt_template
  for delete
  to evidgate_app
  using (false);

drop policy if exists role_prompt_template_owner_backfill on public.role_prompt_template;
create policy role_prompt_template_owner_backfill on public.role_prompt_template
  for all
  to evidgate_owner
  using (true)
  with check (true);

revoke all on public.role_prompt_template from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select on public.role_prompt_template to evidgate_app, evidgate_operator;
