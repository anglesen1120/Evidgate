-- WHY: a person with no Google or Microsoft account signs in with a one-time link sent to the address the account
-- already holds. Only HMACs of the link token, of the browser secret and of a throttled address are stored, so a
-- database read yields no credential and no address.
--
-- SHAPE: two pre-tenant platform tables (no org_id), listed in contracts/rls-exceptions.txt, with the 0110 posture:
-- FORCE row level security, the owner-only `*_owner_backfill` policy, every privilege revoked from the runtime roles
-- and reached only through definers. `organization.magic_link_enabled` switches the method off per organization.
--
-- ADMISSION (evidgate.magic_link_admitting_orgs): a session is user-wide, so one organization that would be reached
-- around its own sign-in rule refuses the whole sign-in, as the Entra tenant rule does. Such an organization is a
-- non-deleted one with an active membership of the user that has the method switched off, lists an Entra tenant, or
-- lists e-mail domains that do not admit the address. Otherwise the user's active organizations admit it.
--
-- evidgate_resolve.magic_link_issue(...) -> (outcome, recipient, preferred_locale), always exactly one row:
--   * throttle, eligibility, challenge insert and the `auth.magic_link_requested` audit rows are one statement of the
--     caller, so an unknown address costs the caller the same statements as a known one;
--   * outcome is `issued` | `throttled` | `busy` | `ineligible` | `ambiguous`; recipient is set only when `issued`.
--     `busy`: an organization's audit chain stayed locked, so no challenge was kept (the throttle count is).
-- evidgate_resolve.magic_link_consume(token, browser) -> (outcome, user_id):
--   * one conditional update consumes, so of two parallel calls one wins;
--   * outcome is `ok` | `wrong_browser` | `gone` | `no_membership` | `account_disabled`.
-- evidgate.magic_link_cleanup(limit) -> rows deleted: challenges and throttle windows older than 24 hours.
--
-- lint: audit-deferred magic-link evidgate_resolve.magic_link_consume, evidgate.magic_link_cleanup
--
-- Rollback: roll the APPLICATION back first — an older build never calls these functions — then drop the three
-- functions, the helper, both tables and `organization.magic_link_enabled`.
--
-- Deploy: migration first, then the application.

set local lock_timeout = '5s';

alter table public.organization
  add column if not exists magic_link_enabled boolean not null default true;

create table if not exists public.magic_link_challenge (
  id              uuid not null,
  user_id         uuid not null,
  token_hmac      bytea not null,
  browser_hmac    bytea not null,
  pepper_version  integer not null,
  created_at      timestamptz not null default now(),
  expires_at      timestamptz not null,
  consumed_at     timestamptz,
  failed_attempts smallint not null default 0,
  constraint magic_link_challenge_pkey primary key (id),
  constraint magic_link_challenge_user_fkey foreign key (user_id) references public."user" (id),
  constraint magic_link_challenge_token_hmac_key unique (token_hmac),
  constraint magic_link_challenge_token_hmac_check check (octet_length(token_hmac) = 32),
  constraint magic_link_challenge_browser_hmac_check check (octet_length(browser_hmac) = 32),
  constraint magic_link_challenge_pepper_version_check check (pepper_version >= 1),
  constraint magic_link_challenge_expires_at_check
    check (expires_at > created_at and expires_at <= created_at + interval '15 minutes'),
  constraint magic_link_challenge_failed_attempts_check check (failed_attempts between 0 and 5)
);

create index if not exists magic_link_challenge_user_created_idx
  on public.magic_link_challenge (user_id, created_at);

create index if not exists magic_link_challenge_expires_at_idx
  on public.magic_link_challenge (expires_at);

create table if not exists public.magic_link_throttle (
  email_hmac        bytea not null,
  window_started_at timestamptz not null,
  attempts          integer not null,
  constraint magic_link_throttle_pkey primary key (email_hmac),
  constraint magic_link_throttle_email_hmac_check check (octet_length(email_hmac) = 32),
  constraint magic_link_throttle_attempts_check check (attempts >= 1)
);

create index if not exists magic_link_throttle_window_started_at_idx
  on public.magic_link_throttle (window_started_at);

alter table public.magic_link_challenge enable row level security;
alter table public.magic_link_challenge force row level security;
drop policy if exists magic_link_challenge_owner_backfill on public.magic_link_challenge;
create policy magic_link_challenge_owner_backfill on public.magic_link_challenge
  for all
  to evidgate_owner
  using (true)
  with check (true);

alter table public.magic_link_throttle enable row level security;
alter table public.magic_link_throttle force row level security;
drop policy if exists magic_link_throttle_owner_backfill on public.magic_link_throttle;
create policy magic_link_throttle_owner_backfill on public.magic_link_throttle
  for all
  to evidgate_owner
  using (true)
  with check (true);

revoke all on public.magic_link_challenge from evidgate_app, evidgate_operator, evidgate_worker_sched;
revoke all on public.magic_link_throttle from evidgate_app, evidgate_operator, evidgate_worker_sched;

-- The organizations a magic link signs this user into, in id order; none when any organization refuses it. The one
-- admission rule, shared by issue and consume. Reached only from the definers below. The domain comparison repeats
-- the bind path's allowlist: blank entries restrict nothing, one trailing root dot is ignored on both sides.
create or replace function evidgate.magic_link_admitting_orgs(
  p_user_id uuid,
  p_email text)
returns setof uuid
language sql
stable
set search_path = ''
as $$
  with member_org as (
    select o.id,
           o.status,
           (not o.magic_link_enabled
            or coalesce(pg_catalog.cardinality(o.allowed_entra_tenant_ids), 0) > 0
            or (exists (select 1
                          from pg_catalog.unnest(o.allowed_email_domains) as d(entry)
                         where pg_catalog.btrim(d.entry, E' \t\r\n') <> '')
                and not exists (
                      select 1
                        from pg_catalog.unnest(o.allowed_email_domains) as d(entry)
                       where pg_catalog.btrim(d.entry, E' \t\r\n') <> ''
                         and pg_catalog.split_part(p_email, '@', 2) <> ''
                         and pg_catalog.lower(pg_catalog.regexp_replace(
                               pg_catalog.btrim(d.entry, E' \t\r\n'), '\.$', '') collate "C")
                             = pg_catalog.regexp_replace(pg_catalog.split_part(p_email, '@', 2), '\.$', '')))
           ) as refuses
      from public.membership m
      join public.organization o on o.id = m.org_id
     where m.user_id = p_user_id
       and m.status = 'active'
       and o.status <> 'deleted'
  )
  select mo.id
    from member_org mo
   where mo.status = 'active'
     and not exists (select 1 from member_org blocked where blocked.refuses)
   order by mo.id
$$;

revoke all on function evidgate.magic_link_admitting_orgs(uuid, text)
  from public, evidgate_app, evidgate_operator, evidgate_worker_sched;

create or replace function evidgate_resolve.magic_link_issue(
  p_email text,
  p_email_hmac bytea,
  p_challenge_id uuid,
  p_token_hmac bytea,
  p_browser_hmac bytea,
  p_pepper_version integer,
  p_limit integer,
  p_window_seconds integer,
  p_lifetime_seconds integer,
  p_request_id text,
  p_trace_id text)
returns table (outcome text, recipient text, preferred_locale text)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_window interval := p_window_seconds * interval '1 second';
  v_attempts integer;
  v_user_id uuid;
  v_recipient text;
  v_locale text;
  v_status text;
  v_matches bigint;
  v_orgs uuid[];
  v_org uuid;
  v_throttled boolean;
  v_send boolean;
  v_busy boolean := false;
begin
  if p_email is null or pg_catalog.char_length(p_email) not between 3 and 254
     or p_challenge_id is null
     or p_limit is null or p_limit not between 1 and 1000
     or p_window_seconds is null or p_window_seconds not between 1 and 86400
     or p_lifetime_seconds is null or p_lifetime_seconds not between 1 and 900 then
    raise exception 'magic_link_issue: invalid arguments' using errcode = '22023';
  end if;

  -- One upsert decides and counts, so parallel requests for one address cannot read the same count; it also holds
  -- the row until commit, which serialises the keep-newest-three step below.
  begin
    insert into public.magic_link_throttle as t (email_hmac, window_started_at, attempts)
    values (p_email_hmac, pg_catalog.now(), 1)
    on conflict (email_hmac) do update
      set window_started_at = case when t.window_started_at + v_window <= pg_catalog.now()
                                   then pg_catalog.now() else t.window_started_at end,
          attempts = case when t.window_started_at + v_window <= pg_catalog.now()
                          then 1 else least(t.attempts + 1, p_limit + 1) end
    returning t.attempts into v_attempts;
  exception when lock_not_available then
    -- Parallel requests queued behind one that waits on a busy audit chain: the same silent answer, uncounted.
    v_busy := true;
  end;

  -- `lower(email)` uses the 0041 index; the C-collation comparison keeps a non-ASCII stored address from folding
  -- onto an ASCII one.
  select u.id, u.email, u.preferred_locale, u.status, pg_catalog.count(*) over ()
    into v_user_id, v_recipient, v_locale, v_status, v_matches
    from public."user" u
   where pg_catalog.lower(u.email) = p_email
     and pg_catalog.lower(u.email collate "C") = p_email
   order by u.id
   limit 1;

  v_orgs := array(
    select admitted
      from evidgate.magic_link_admitting_orgs(
             case when v_matches = 1 and v_status = 'active' then v_user_id end, p_email) as admitted);

  v_throttled := v_attempts > p_limit;
  v_send := not v_busy and not v_throttled and pg_catalog.cardinality(v_orgs) > 0;

  begin
    update public.magic_link_challenge c
       set consumed_at = pg_catalog.now()
     where v_send
       and c.user_id = v_user_id
       and c.consumed_at is null
       and c.id not in (
             select newest.id
               from public.magic_link_challenge newest
              where newest.user_id = v_user_id
                and newest.consumed_at is null
                and newest.expires_at > pg_catalog.now()
              order by newest.created_at desc, newest.id desc
              limit 2);

    insert into public.magic_link_challenge
      (id, user_id, token_hmac, browser_hmac, pepper_version, created_at, expires_at)
    select p_challenge_id, v_user_id, p_token_hmac, p_browser_hmac, p_pepper_version, pg_catalog.now(),
           pg_catalog.now() + p_lifetime_seconds * interval '1 second'
     where v_send;

    if v_send then
      foreach v_org in array v_orgs loop
        perform evidgate.audit_append_user_event(
          'auth.magic_link_requested', v_org, v_user_id, 'user', v_user_id::text,
          pg_catalog.jsonb_build_object('provider', 'email'), p_request_id, p_trace_id);
      end loop;
    end if;
  exception when lock_not_available then
    -- A busy audit chain answers like an ineligible address: nothing is kept but the throttle count.
    v_send := false;
    v_busy := true;
  end;

  return query
    select case when v_throttled then 'throttled'
                when v_busy then 'busy'
                when v_matches > 1 then 'ambiguous'
                when v_send then 'issued'
                else 'ineligible'
           end,
           case when v_send then v_recipient end,
           case when v_send then v_locale end;
end
$$;

create or replace function evidgate_resolve.magic_link_consume(
  p_token_hmac bytea,
  p_browser_hmac bytea)
returns table (outcome text, user_id uuid)
language plpgsql
volatile
security definer
set search_path = ''
set lock_timeout = '2000'
as $$
declare
  v_user_id uuid;
  v_status text;
  v_email text;
begin
  update public.magic_link_challenge c
     set consumed_at = pg_catalog.now()
   where c.token_hmac = p_token_hmac
     and c.browser_hmac = p_browser_hmac
     and c.consumed_at is null
     and c.failed_attempts < 5
     and c.expires_at > pg_catalog.now()
  returning c.user_id into v_user_id;

  if v_user_id is null then
    -- Another browser never consumes; its fifth attempt leaves the challenge dead.
    update public.magic_link_challenge c
       set failed_attempts = c.failed_attempts + 1
     where c.token_hmac = p_token_hmac
       and c.browser_hmac <> p_browser_hmac
       and c.consumed_at is null
       and c.failed_attempts < 5
       and c.expires_at > pg_catalog.now();

    return query select case when found then 'wrong_browser' else 'gone' end, null::uuid;
    return;
  end if;

  select u.status, pg_catalog.lower(u.email collate "C")
    into v_status, v_email
    from public."user" u
   where u.id = v_user_id;

  if v_status is distinct from 'active' then
    return query select 'account_disabled'::text, v_user_id;
    return;
  end if;

  if not exists (select 1 from evidgate.magic_link_admitting_orgs(v_user_id, v_email)) then
    return query select 'no_membership'::text, v_user_id;
    return;
  end if;

  return query select 'ok'::text, v_user_id;
end
$$;

-- Time comes from the server clock; the batch bound keeps one call's locks short (cap 10 000 per table).
create or replace function evidgate.magic_link_cleanup(
  p_limit integer)
returns integer
language plpgsql
volatile
security definer
set search_path = ''
as $$
declare
  v_limit integer := least(greatest(coalesce(p_limit, 0), 0), 10000);
  v_cutoff timestamptz := pg_catalog.now() - interval '24 hours';
  v_challenges integer := 0;
  v_windows integer := 0;
begin
  with batch as (
    select c.id
      from public.magic_link_challenge c
     where c.expires_at < v_cutoff
     order by c.expires_at
     limit v_limit
       for update skip locked
  )
  delete from public.magic_link_challenge c
   using batch b
   where c.id = b.id;
  get diagnostics v_challenges = row_count;

  with batch as (
    select t.email_hmac
      from public.magic_link_throttle t
     where t.window_started_at < v_cutoff
     order by t.window_started_at
     limit v_limit
       for update skip locked
  )
  delete from public.magic_link_throttle t
   using batch b
   where t.email_hmac = b.email_hmac;
  get diagnostics v_windows = row_count;

  return v_challenges + v_windows;
end
$$;

revoke all on function evidgate_resolve.magic_link_issue(
  text, bytea, uuid, bytea, bytea, integer, integer, integer, integer, text, text) from public;
revoke all on function evidgate_resolve.magic_link_consume(bytea, bytea) from public;
revoke all on function evidgate.magic_link_cleanup(integer) from public;

grant execute on function evidgate_resolve.magic_link_issue(
  text, bytea, uuid, bytea, bytea, integer, integer, integer, integer, text, text) to evidgate_app;
grant execute on function evidgate_resolve.magic_link_consume(bytea, bytea) to evidgate_app;
grant execute on function evidgate.magic_link_cleanup(integer) to evidgate_worker_sched;
