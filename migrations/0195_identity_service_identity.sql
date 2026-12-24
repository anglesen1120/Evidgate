-- 0195_identity_service_identity.sql
-- Why: a tenant's own agent signs in with a key pair of its own, bound to one agent pool. The server keeps the public
--   key only, and remembers each assertion id once so that a captured assertion cannot be used again.
-- What: public.service_identity and public.agent_token_issue, two tenant tables under FORCE row level security; the
--   pre-tenant lookup evidgate_resolve.resolve_service_identity(uuid); the sweep
--   evidgate.purge_expired_agent_token_issue(integer). The permissions service_identity:read and
--   service_identity:write stop being reserved, since the routes that enforce them ship now.
-- Guards: the key, the pool, the organization, the expiry and the creator of an identity never change for any role,
--   and a revocation is never undone or rewritten.
-- Lock: two new tables and two rows of public.permission; the foreign keys take SHARE ROW EXCLUSIVE on organization,
--   agent_pool and membership for the rest of the transaction (writes wait, reads continue); lock_timeout 5 s stops a
--   deploy that queues behind a writer.
-- Rollback: stop the routes, then drop both tables and the three functions and set the two permissions reserved again.
--   Dropping the tables deletes live credentials.
set local lock_timeout = '5s';

do $seed$
begin
  update public.permission
     set reserved = false
   where code in ('service_identity:read', 'service_identity:write');
end
$seed$;

create table if not exists public.service_identity (
  id uuid not null,
  org_id uuid not null,
  pool_id uuid not null,
  name text not null,
  public_key bytea not null,
  expires_at timestamptz not null,
  revoked_at timestamptz,
  last_seen_at timestamptz,
  created_by uuid not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint service_identity_pkey primary key (id),
  constraint service_identity_org_id_key unique (org_id, id),
  constraint service_identity_org_fk foreign key (org_id) references public.organization (id),
  constraint service_identity_pool_fk foreign key (org_id, pool_id) references public.agent_pool (org_id, id),
  constraint service_identity_created_by_fk
    foreign key (org_id, created_by) references public.membership (org_id, id),
  constraint service_identity_name_length_check check (char_length(name) between 1 and 120),
  -- The DER SubjectPublicKeyInfo of an ECDSA P-256 key is always 91 bytes.
  constraint service_identity_public_key_check check (octet_length(public_key) = 91),
  -- 8760 hours, not "365 days": a day-based interval follows the session time zone's clock changes.
  constraint service_identity_expiry_check
    check (expires_at > created_at and expires_at <= created_at + interval '8760 hours'),
  constraint service_identity_revoked_check check (revoked_at is null or revoked_at >= created_at),
  constraint service_identity_version_check check (version >= 1)
);

create index if not exists service_identity_org_created_idx
  on public.service_identity (org_id, created_at, id);

create index if not exists service_identity_org_pool_idx
  on public.service_identity (org_id, pool_id);

drop trigger if exists service_identity_set_updated_at_and_version on public.service_identity;
create trigger service_identity_set_updated_at_and_version
  before update on public.service_identity
  for each row execute function public.set_updated_at_and_version();

create or replace function evidgate.service_identity_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if new.id is distinct from old.id
       or new.org_id is distinct from old.org_id
       or new.pool_id is distinct from old.pool_id
       or new.public_key is distinct from old.public_key
       or new.expires_at is distinct from old.expires_at
       or new.created_by is distinct from old.created_by
       or new.created_at is distinct from old.created_at then
      raise exception 'service_identity_immutable: the key, pool and tenant of an identity never change (UPDATE)'
        using errcode = '23514';
    end if;

    if old.revoked_at is not null and new.revoked_at is distinct from old.revoked_at then
      raise exception 'service_identity_revoked_final: a revocation is never undone or rewritten'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.service_identity_guard() from public;
grant execute on function evidgate.service_identity_guard() to evidgate_app;

drop trigger if exists service_identity_guard on public.service_identity;
create trigger service_identity_guard
  before update on public.service_identity
  for each row execute function evidgate.service_identity_guard();

alter table public.service_identity enable row level security;
alter table public.service_identity force row level security;

drop policy if exists service_identity_app_tenant on public.service_identity;
create policy service_identity_app_tenant on public.service_identity
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

-- `force row level security` applies to the table owner too: the resolver and the migration role need a policy.
drop policy if exists service_identity_owner_backfill on public.service_identity;
create policy service_identity_owner_backfill on public.service_identity
  for all to evidgate_owner using (true) with check (true);

revoke all on public.service_identity from public;
revoke all on public.service_identity from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.service_identity to evidgate_app;
grant insert (id, org_id, pool_id, name, public_key, expires_at, created_by, created_at)
  on public.service_identity to evidgate_app;
grant update (revoked_at, last_seen_at) on public.service_identity to evidgate_app;

create table if not exists public.agent_token_issue (
  id uuid not null default gen_random_uuid(),
  org_id uuid not null,
  service_identity_id uuid not null,
  assertion_id text not null,
  expires_at timestamptz not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  -- One token for each assertion id of an identity, also when two requests arrive together.
  constraint agent_token_issue_pkey primary key (org_id, service_identity_id, assertion_id),
  constraint agent_token_issue_org_id_key unique (org_id, id),
  constraint agent_token_issue_identity_fk
    foreign key (org_id, service_identity_id) references public.service_identity (org_id, id),
  constraint agent_token_issue_assertion_id_check check (char_length(assertion_id) between 1 and 128)
);

create index if not exists agent_token_issue_expires_idx on public.agent_token_issue (expires_at);

drop trigger if exists agent_token_issue_set_updated_at_and_version on public.agent_token_issue;
create trigger agent_token_issue_set_updated_at_and_version
  before update on public.agent_token_issue
  for each row
  execute function public.set_updated_at_and_version();

alter table public.agent_token_issue enable row level security;
alter table public.agent_token_issue force row level security;

drop policy if exists agent_token_issue_app_tenant on public.agent_token_issue;
create policy agent_token_issue_app_tenant on public.agent_token_issue
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists agent_token_issue_owner_backfill on public.agent_token_issue;
create policy agent_token_issue_owner_backfill on public.agent_token_issue
  for all to evidgate_owner using (true) with check (true);

revoke all on public.agent_token_issue from public;
revoke all on public.agent_token_issue from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.agent_token_issue to evidgate_app;
grant insert (id, org_id, service_identity_id, assertion_id, expires_at) on public.agent_token_issue to evidgate_app;

-- The token exchange names no organization: the identity id in the assertion picks one, and the assertion is then
-- verified inside that tenant scope. Nothing here proves the caller, so the lookup returns two ids and writes nothing.
-- lint: audit-deferred bearer-handler evidgate_resolve.resolve_service_identity
create or replace function evidgate_resolve.resolve_service_identity(p_identity uuid)
  returns table (org_id uuid, pool_id uuid)
  language sql stable
  security definer
  set search_path = ''
  as $$
    select s.org_id, s.pool_id
      from public.service_identity s
     where s.id = p_identity
  $$;

revoke all on function evidgate_resolve.resolve_service_identity(uuid) from public;
grant execute on function evidgate_resolve.resolve_service_identity(uuid) to evidgate_app;

-- Rows stay a day past the assertion's expiry, far longer than the assertion can still be presented.
create or replace function evidgate.purge_expired_agent_token_issue(p_limit integer) returns integer
  language sql
  security definer
  set search_path = ''
  as $$
    with batch as (
      select r.org_id, r.service_identity_id, r.assertion_id
        from public.agent_token_issue r
       where r.expires_at < now() - interval '24 hours'
       order by r.expires_at
       limit least(greatest(p_limit, 0), 10000)
         for update skip locked
    ), removed as (
      delete from public.agent_token_issue r
       using batch b
       where r.org_id = b.org_id
         and r.service_identity_id = b.service_identity_id
         and r.assertion_id = b.assertion_id
      returning 1
    )
    select count(*)::integer from removed
  $$;

revoke all on function evidgate.purge_expired_agent_token_issue(integer) from public;
grant execute on function evidgate.purge_expired_agent_token_issue(integer) to evidgate_worker_sched;
