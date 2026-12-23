-- 0161_identity_login_providers.sql
--
-- Why: GitHub is no longer a sign-in provider. A `github` identity row must not
--   keep a user bound to a removed login path, and the shared provider check must
--   refuse GitHub while other providers stay usable.
-- What: notice (count only) how many users lose their only identity, delete the
--   `provider = 'github'` rows from `public.user_identity`, then tighten
--   `user_identity_provider_check` to `provider in ('google')`. Users, memberships,
--   invites, sessions and audit rows are not touched.
-- Locks: one table scan and ACCESS EXCLUSIVE for the constraint swap on
--   `public.user_identity`; `lock_timeout` bounds the wait.
-- Rollback: restore 0041's two-provider check and the deleted rows from the
--   pre-deploy backup (nothing reconstructs them from another table).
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
  if exists (
    select 1
      from pg_catalog.pg_constraint c
      join pg_catalog.pg_class rel on rel.oid = c.conrelid
      join pg_catalog.pg_namespace n on n.oid = rel.relnamespace
     where n.nspname = 'public'
       and rel.relname = 'user_identity'
       and c.conname = 'user_identity_provider_check'
       and pg_catalog.pg_get_constraintdef(c.oid) like '%github%')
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
    execute 'alter table public.user_identity add constraint user_identity_provider_check check (provider in (''google''))';
  end if;
end
$$;
