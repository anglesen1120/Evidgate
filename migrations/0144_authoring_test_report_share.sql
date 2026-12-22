-- 0144_authoring_test_report_share.sql
-- Why: a report owner needs to show one finished report to a reader who has no account, without handing out a
--   session or any project access. A link is a bearer secret for ONE frozen snapshot, never for the project behind it.
-- What: public.test_report_share (one row per link; a report may carry several, each revoked alone and never edited)
--   and evidgate_resolve.resolve_report_share(prefix), the one pre-tenant lookup of the public read route.
-- Token: `evg_share_<12 char prefix>_<43 char base64url secret>`. Only the prefix, HMAC-SHA256 of the secret under a
--   pepper of the shared credential ring (with a purpose label, so no hash equals an API or CI token hash) and the
--   pepper version are stored: a database dump holds nothing a reader can use. The prefix is platform-wide unique
--   because the resolver runs before any tenant scope exists.
-- State: derived, except revocation. `revoked_at` set -> revoked; `expires_at` not after now() -> expired; otherwise
--   active. Expiry is mandatory, at most 90 days after creation, and never extended: a replacement is a new row.
-- Tenancy: composite FK (org_id, project_id, report_id) -> test_report, so a link cannot name a report of another
--   project or tenant. FORCE RLS with a `to evidgate_app` policy and the owner backfill FORCE needs; the table is a
--   normal tenant table, so it is not an entry of contracts/rls-exceptions.txt.
-- Grants: evidgate_app holds SELECT, a column-scoped INSERT and UPDATE on revoked_at only, and no DELETE; the operator
--   and sweep roles hold nothing. 0001's default privileges give a new table full DML, so the revokes come first.
-- Guard: evidgate.test_report_share_guard refuses, for every role, any change of the credential identity, the report,
--   the expiry or the creation columns, any second write of revoked_at (a re-revoke or an un-revoke), and any DELETE
--   except by evidgate_owner.
-- Resolver: returns ids only (no status, no hash); revocation, expiry and a deleted project or organization are
--   judged once, in the tenant scope, by the read query, before the HMAC is checked.
-- Order: after 0143; the migrator refuses a gap. Additive for every reader, so migrate before the API that serves it.
-- Lock: new table only; the lock_timeout below makes a blocked migration fail instead of queueing.
-- Purge order for the owner erasure path: delete test_report_share rows before the test_report rows they name (23503
--   otherwise); a share goes with its report. Only evidgate_owner may delete.
-- Rollback: stop the writer, then drop evidgate_resolve.resolve_report_share(text), public.test_report_share and
--   evidgate.test_report_share_guard(); nothing else reads them. Dropping the table ends every live link.
set local lock_timeout = '5s';

create table if not exists public.test_report_share (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  report_id uuid not null,
  prefix text not null,
  token_hmac bytea not null,
  pepper_version integer not null,
  expires_at timestamptz not null,
  revoked_at timestamptz,
  -- Nullable author: a CI or agent principal has no membership row, and MATCH SIMPLE then leaves it unenforced.
  created_by uuid,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint test_report_share_pkey primary key (id),
  constraint test_report_share_org_id_key unique (org_id, id),
  constraint test_report_share_prefix_key unique (prefix),
  constraint test_report_share_report_fk foreign key (org_id, project_id, report_id)
    references public.test_report (org_id, project_id, id),
  constraint test_report_share_created_by_fk foreign key (org_id, created_by)
    references public.membership (org_id, id),
  constraint test_report_share_prefix_check check (prefix ~ '^[A-Za-z0-9]{12}$'),
  constraint test_report_share_hmac_length_check check (octet_length(token_hmac) = 32),
  constraint test_report_share_pepper_version_check check (pepper_version >= 1),
  constraint test_report_share_expiry_check
    check (expires_at > created_at and expires_at <= created_at + interval '90 days'),
  constraint test_report_share_revoked_after_created_check check (revoked_at is null or revoked_at >= created_at),
  constraint test_report_share_version_check check (version >= 1)
);

-- The list of one report's links: newest first, keyset by (created_at, id); the report is the predicate it always carries.
create index if not exists test_report_share_report_created_idx
  on public.test_report_share (org_id, project_id, report_id, created_at desc, id desc);
create index if not exists test_report_share_created_by_idx
  on public.test_report_share (org_id, created_by)
  where created_by is not null;

drop trigger if exists test_report_share_set_updated_at_and_version on public.test_report_share;
create trigger test_report_share_set_updated_at_and_version
  before update on public.test_report_share
  for each row execute function public.set_updated_at_and_version();

-- The guard fires before the convention trigger (trigger names run in alphabetical order), so it compares the
-- caller's values; updated_at and version are the convention trigger's and are not compared.
create or replace function evidgate.test_report_share_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'test_report_share_guard: only the owner erasure path deletes a share (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.project_id is distinct from old.project_id
       or new.report_id is distinct from old.report_id
       or new.prefix is distinct from old.prefix
       or new.token_hmac is distinct from old.token_hmac
       or new.pepper_version is distinct from old.pepper_version
       or new.expires_at is distinct from old.expires_at
       or new.created_by is distinct from old.created_by
       or new.created_at is distinct from old.created_at then
      raise exception 'test_report_share_guard: a share keeps its credential, report and expiry for life; issue a new one'
        using errcode = '23514';
    end if;

    if old.revoked_at is not null and new.revoked_at is distinct from old.revoked_at then
      raise exception 'test_report_share_guard: a revocation is never rewritten'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.test_report_share_guard() from public;
grant execute on function evidgate.test_report_share_guard() to evidgate_app;

drop trigger if exists test_report_share_guard on public.test_report_share;
create trigger test_report_share_guard
  before update or delete on public.test_report_share
  for each row execute function evidgate.test_report_share_guard();

alter table public.test_report_share enable row level security;
alter table public.test_report_share force row level security;

drop policy if exists test_report_share_app_tenant on public.test_report_share;
create policy test_report_share_app_tenant on public.test_report_share
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists test_report_share_owner_backfill on public.test_report_share;
create policy test_report_share_owner_backfill on public.test_report_share
  for all to evidgate_owner using (true) with check (true);

-- The insert is column-scoped so a link cannot be backdated and its convention columns stay at their defaults.
revoke insert, update, delete on public.test_report_share from evidgate_app;
grant select on public.test_report_share to evidgate_app;
grant insert (id, org_id, project_id, report_id, prefix, token_hmac, pepper_version, expires_at, created_by)
  on public.test_report_share to evidgate_app;
grant update (revoked_at) on public.test_report_share to evidgate_app;
revoke all on public.test_report_share from evidgate_operator;
revoke all on public.test_report_share from evidgate_worker_sched;

-- lint: audit-deferred bearer-handler evidgate_resolve.resolve_report_share
--
-- The pre-tenant lookup of the public read route: the prefix is all the caller knows. It returns the three ids the
-- route needs to open the tenant scope and nothing else, so a known prefix reveals neither the state nor the hash of
-- a link. No audit row is written on purpose: the call runs before any credential is proven, so a row per call
-- would let an unauthenticated prefix probe write into the audit chain of an org it only guessed.
create or replace function evidgate_resolve.resolve_report_share(p_prefix text)
returns table (org_id uuid, project_id uuid, share_id uuid)
language sql
stable
security definer
set search_path = ''
as $$
  select s.org_id, s.project_id, s.id
    from public.test_report_share s
   where s.prefix = p_prefix
$$;

revoke all on function evidgate_resolve.resolve_report_share(text) from public;
grant execute on function evidgate_resolve.resolve_report_share(text) to evidgate_app;
