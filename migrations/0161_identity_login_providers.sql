-- 0161_identity_login_providers.sql
--
-- Why: GitHub is no longer a sign-in provider and Microsoft Entra ID is one. A `github`
--   identity row must not keep a user bound to a removed login path; an `entra` identity
--   must be storable; and an organization must be able to name the Entra tenants whose
--   users may sign in to it (a tenant admin controls its users' addresses, so the tenant
--   list, not the e-mail domain, is the trust boundary for Entra).
-- What: notice (count only) how many users lose their only identity, delete the
--   `provider = 'github'` rows from `public.user_identity`, then set
--   `user_identity_provider_check` to `provider in ('google', 'entra')`. Add
--   `organization.allowed_entra_tenant_ids uuid[]` (null = no list) with three named checks
--   (at most 16 ids, no NULL element, neither the all-zero id nor Microsoft's personal-accounts
--   tenant). Re-create `evidgate_resolve.login_upsert_identity` so an unknown identity that
--   brings no address creates nothing (an account needs a verified address) while a known
--   identity signs in without one, and add `evidgate_resolve.entra_tenant_admits_user`, the
--   sign-in policy: true only when the user holds an active membership in at least one
--   non-deleted organization and EVERY such organization lists the tenant. Users,
--   memberships, invites, sessions and audit rows are not touched.
-- Locks: one table scan and ACCESS EXCLUSIVE for the constraint swap on
--   `public.user_identity`; a nullable column add and three constraint adds on
--   `public.organization` (a small table, the new column is all NULL); `lock_timeout`
--   bounds every wait.
-- Rollback: drop the three organization checks, the column and
--   `evidgate_resolve.entra_tenant_admits_user`, restore 0042's `login_upsert_identity`
--   body and 0041's two-provider check, and restore the deleted rows from the pre-deploy
--   backup (nothing reconstructs them from another table).
--
-- lint: audit-deferred 02.3.1-T4.2 evidgate_resolve.entra_tenant_admits_user
set local lock_timeout = '5s';

do $$
declare
  lost_only_identity bigint;
begin
  select count(distinct ui.user_id)
    into lost_only_identity
    from public.user_identity ui
   where ui.provider = 'github'
     and not exists (
       select 1
         from public.user_identity other
        where other.user_id = ui.user_id
          and other.provider <> 'github');

  raise notice '0161_identity_login_providers: % user(s) lose their only identity', lost_only_identity;
end
$$;

-- The owner backfill policy (0041) permits this delete under FORCE RLS.
delete from public.user_identity where provider = 'github';

do $$
begin
  -- Swap any older definition (0041's github+google, or an earlier google-only form of this file).
  if exists (
    select 1
      from pg_catalog.pg_constraint c
      join pg_catalog.pg_class rel on rel.oid = c.conrelid
      join pg_catalog.pg_namespace n on n.oid = rel.relnamespace
     where n.nspname = 'public'
       and rel.relname = 'user_identity'
       and c.conname = 'user_identity_provider_check'
       and pg_catalog.pg_get_constraintdef(c.oid) not like '%entra%')
  then
    execute 'alter table public.user_identity drop constraint user_identity_provider_check';
  end if;

  if not exists (
    select 1
      from pg_catalog.pg_constraint c
      join pg_catalog.pg_class rel on rel.oid = c.conrelid
      join pg_catalog.pg_namespace n on n.oid = rel.relnamespace
     where n.nspname = 'public'
       and rel.relname = 'user_identity'
       and c.conname = 'user_identity_provider_check')
  then
    execute 'alter table public.user_identity add constraint user_identity_provider_check check (provider in (''google'', ''entra''))';
  end if;
end
$$;

-- The organization's Entra tenant allow list. NULL means no list; an empty array is a list that admits
-- nobody. `evidgate_app` already holds table-level UPDATE on `organization` (0004), so the PATCH writes it
-- exactly like `allowed_email_domains`; no grant changes.
alter table public.organization
  add column if not exists allowed_entra_tenant_ids uuid[];

do $$
begin
  if not exists (
    select 1 from pg_catalog.pg_constraint c
      join pg_catalog.pg_class rel on rel.oid = c.conrelid
      join pg_catalog.pg_namespace n on n.oid = rel.relnamespace
     where n.nspname = 'public' and rel.relname = 'organization'
       and c.conname = 'organization_entra_tenants_count_check')
  then
    execute 'alter table public.organization add constraint organization_entra_tenants_count_check check (allowed_entra_tenant_ids is null or cardinality(allowed_entra_tenant_ids) <= 16)';
  end if;

  if not exists (
    select 1 from pg_catalog.pg_constraint c
      join pg_catalog.pg_class rel on rel.oid = c.conrelid
      join pg_catalog.pg_namespace n on n.oid = rel.relnamespace
     where n.nspname = 'public' and rel.relname = 'organization'
       and c.conname = 'organization_entra_tenants_null_element_check')
  then
    execute 'alter table public.organization add constraint organization_entra_tenants_null_element_check check (allowed_entra_tenant_ids is null or array_position(allowed_entra_tenant_ids, null) is null)';
  end if;

  -- The all-zero id and Microsoft''s personal-accounts tenant are never a customer tenant.
  if not exists (
    select 1 from pg_catalog.pg_constraint c
      join pg_catalog.pg_class rel on rel.oid = c.conrelid
      join pg_catalog.pg_namespace n on n.oid = rel.relnamespace
     where n.nspname = 'public' and rel.relname = 'organization'
       and c.conname = 'organization_entra_tenants_reserved_check')
  then
    execute 'alter table public.organization add constraint organization_entra_tenants_reserved_check check (allowed_entra_tenant_ids is null or not (allowed_entra_tenant_ids && array[''00000000-0000-0000-0000-000000000000''::uuid, ''9188040d-6c67-4c5b-b112-36a304b66dad''::uuid]))';
  end if;
end
$$;

-- 0042's function with one change: an unknown identity that brings no address creates nothing and returns
-- no row (`user.email` is NOT NULL and an account needs a verified address); a known identity signs in
-- without one. The rest of the body is 0042's.
create or replace function evidgate_resolve.login_upsert_identity(
  p_provider text,
  p_subject text,
  p_email text,
  p_display_name text,
  p_user_id uuid,
  p_identity_id uuid)
returns table (user_id uuid, status text)
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_user_id uuid;
  v_status text;
begin
  -- The identity key, and only it (D3/AC6): `email` is never a lookup key here.
  v_user_id := (select ui.user_id
                  from public.user_identity ui
                 where ui.provider = p_provider
                   and ui.subject = p_subject);

  if v_user_id is null then
    if coalesce(btrim(p_email), '') = '' then
      -- Nothing is created: the caller answers no_membership and no row of this person exists.
      return;
    end if;

    -- A provider `name` is unbounded and `user.display_name` is 1..200 (0041), so the value is cut here,
    -- the same way a bad address is nulled in `session_create`: a long profile name must not abort a login
    -- that every other gate admitted. An empty or absent name stays NULL rather than violating the lower bound.
    insert into public."user" (id, email, display_name, last_login_at)
    values (
      p_user_id,
      p_email,
      nullif(left(coalesce(p_display_name, ''), 200), ''),
      now());

    -- The unique key decides a concurrent first login of the same identity (also validated by
    -- `user_identity_provider_check` on `provider`, so an unknown provider never lands here).
    insert into public.user_identity (id, user_id, provider, subject, email_at_provider)
    values (p_identity_id, p_user_id, p_provider, p_subject, p_email)
    on conflict (provider, subject) do nothing;

    if found then
      v_user_id := p_user_id;
    else
      -- Lost the race: the user this call created has no identity and must not survive as an orphan.
      delete from public."user" u
       where u.id = p_user_id
         and not exists (select 1 from public.user_identity ui where ui.user_id = p_user_id);
      v_user_id := (select ui.user_id
                      from public.user_identity ui
                     where ui.provider = p_provider
                       and ui.subject = p_subject);
    end if;
  end if;

  if v_user_id is null then
    -- Unreachable: the insert above either created the identity or found the winner. Fail closed
    -- rather than hand back a session for an account nobody owns. The message carries no identifier.
    raise exception 'the verified identity has no owning user after upsert'
      using errcode = 'P0002';
  end if;

  v_status := (select u.status from public."user" u where u.id = v_user_id);

  if v_status = 'active' then
    update public."user" u
       set last_login_at = now(),
           -- A provider that stopped sending a name (or sent an empty one) must not erase the one we have.
           display_name = coalesce(
             nullif(left(coalesce(p_display_name, ''), 200), ''),
             u.display_name),
           updated_at = now()
     where u.id = v_user_id;

    update public.user_identity ui
       set email_at_provider = p_email
     where ui.provider = p_provider
       and ui.subject = p_subject;
  end if;

  return query select v_user_id, v_status;
end
$$;

-- The Entra sign-in policy, one statement. True only when the user holds at least one `active`
-- membership in a non-deleted organization AND every such organization lists the tenant. A NULL or empty
-- list does not list it (`x = any(null)` is NULL, coalesced to false); pending, removed, revoked or expired
-- memberships and deleted organizations do not count; a suspended organization does, so suspending an
-- organization never widens who may sign in elsewhere. No row limit: a cap would silently skip an
-- organization that does not list the tenant.
create or replace function evidgate_resolve.entra_tenant_admits_user(p_user_id uuid, p_tenant_id uuid)
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select p_tenant_id is not null
     and exists (
       select 1
         from public.membership m
         join public.organization o on o.id = m.org_id
        where m.user_id = p_user_id
          and m.status = 'active'
          and o.status <> 'deleted')
     and not exists (
       select 1
         from public.membership m
         join public.organization o on o.id = m.org_id
        where m.user_id = p_user_id
          and m.status = 'active'
          and o.status <> 'deleted'
          and not coalesce(p_tenant_id = any (o.allowed_entra_tenant_ids), false))
$$;

revoke all on function evidgate_resolve.entra_tenant_admits_user(uuid, uuid) from public;
grant execute on function evidgate_resolve.entra_tenant_admits_user(uuid, uuid) to evidgate_app;
