-- 0166_notification_email.sql
-- Why: the platform has one outbound email channel. A feature records the mail it wants on its own transaction and the
--   worker sends it; the invite mail also needs its single-use token at send time, which until now was never stored.
-- What: public.notification (one row per organisation and key; guarded state machine; terminal rows immutable except
--   the blanking of the address); public.invite_mail_secret (the invite token sealed with the Data Protection ring,
--   at most one per membership); a trigger on membership that deletes the sealed token when the invite stops being the
--   pending one it was minted for; evidgate.invite_recipient_locale (the invitee's own language, when an account with
--   that address exists); evidgate.notification_retention (sweeps sealed tokens after 24 h, blanks addresses 30 days
--   after a terminal state, deletes notifications 90 days after creation).
-- Sealed token: a database dump plus the Data Protection key ring (which lives in the same database) opens a sealed
--   token for as long as its row exists: until the mail ends, the invite changes, or the hourly sweep removes rows
--   older than 24 h. No row is written while mail is off.
-- Foreign keys: both cascade, unlike the NO ACTION default. An address and a sealed token must not outlive their
--   organisation or membership, and no other code removes these rows.
-- Order: after 0165; the migrator refuses a gap in the numbering.
-- Lock: two new tables; CREATE TRIGGER takes SHARE ROW EXCLUSIVE on public.membership for the rest of the
--   transaction (writes wait, reads continue); lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: drop the membership trigger, the four functions this file creates and both tables.
set local lock_timeout = '5s';

-- A CHECK cannot carry a subquery, so the shape of params needs a function. The key list and the token pattern are
-- the database's half of "no secret and no link in params".
create or replace function evidgate.notification_params_valid(p_params jsonb) returns boolean
  language sql
  immutable
  set search_path = ''
  as $$
    select coalesce(
      case when jsonb_typeof(p_params) = 'object' and octet_length(p_params::text) <= 2048 then
        not exists (
          select 1
            from jsonb_each(p_params) as entry
           where entry.key not in ('organization_name', 'membership_id', 'invite_version', 'expires_at', 'metric',
                                   'used_percent', 'period')
              or jsonb_typeof(entry.value) not in ('string', 'number', 'boolean')
              or char_length(entry.value #>> '{}') > 200
              or (entry.value #>> '{}') ~ '[\u0001-\u001f\u007f-\u009f]'
              or (entry.value #>> '{}') ~ 'evgi_[0-9A-Za-z]{12}_')
      else false end,
      false)
  $$;

revoke all on function evidgate.notification_params_valid(jsonb) from public;
grant execute on function evidgate.notification_params_valid(jsonb) to evidgate_app;

create table if not exists public.notification (
  id uuid not null,
  org_id uuid not null,
  notification_key text not null,
  template text not null,
  locale text not null,
  recipient_email text,
  params jsonb not null,
  state text not null default 'pending',
  attempts bigint not null default 0,
  provider_message_id text,
  last_error_code text,
  expires_at timestamptz not null,
  created_at timestamptz not null default now(),
  sent_at timestamptz,
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint notification_pkey primary key (id),
  constraint notification_org_id_key unique (org_id, id),
  constraint notification_org_key_key unique (org_id, notification_key),
  constraint notification_org_fk foreign key (org_id) references public.organization (id) on delete cascade,
  constraint notification_key_check check (
    char_length(notification_key) between 1 and 200 and notification_key !~ '[\u0001-\u001f\u007f-\u009f]'),
  constraint notification_template_check check (template in ('invite', 'support_grant', 'quota_warning')),
  constraint notification_locale_check check (locale in ('vi', 'en')),
  constraint notification_state_check check (state in ('pending', 'sending', 'sent', 'failed', 'dead_letter')),
  -- One bare address: no control character, space or list separator can reach a header. Null only once blanked.
  constraint notification_recipient_check check (
    case when recipient_email is null then state in ('sent', 'failed', 'dead_letter')
         else char_length(recipient_email) between 3 and 320
              and recipient_email !~ '[\u0001-\u0020\u007f-\u009f<>,;]'
              and recipient_email like '_%@_%'
    end),
  constraint notification_params_check check (evidgate.notification_params_valid(params)),
  constraint notification_attempts_check check (attempts >= 0),
  constraint notification_provider_message_id_check check (
    provider_message_id is null
    or (char_length(provider_message_id) between 1 and 200 and provider_message_id !~ '[\u0001-\u001f\u007f-\u009f]')),
  constraint notification_last_error_code_check check (
    last_error_code is null or last_error_code ~ '^[a-z0-9_]{1,64}$'),
  constraint notification_sent_at_check check ((state = 'sent') = (sent_at is not null))
);

create index if not exists notification_org_state_idx on public.notification (org_id, state);
create index if not exists notification_blank_due_idx on public.notification (updated_at)
  where state in ('sent', 'failed', 'dead_letter') and recipient_email is not null;
create index if not exists notification_created_at_idx on public.notification (created_at);
create index if not exists notification_stranded_idx on public.notification (expires_at)
  where state in ('pending', 'sending');

-- pending -> sending -> sent; sending goes back to pending for a retry, or ends failed / dead_letter; a pending row
-- can end failed without a send. sending -> sending is the re-claim after a worker died mid-attempt.
create or replace function evidgate.notification_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if old.state in ('sent', 'failed', 'dead_letter') then
      if new.recipient_email is null
         and (to_jsonb(new) - 'recipient_email') = (to_jsonb(old) - 'recipient_email') then
        return new;
      end if;
      raise exception 'notification_terminal: a % row is immutable', old.state using errcode = '23514';
    end if;
    if (new.id, new.org_id, new.notification_key, new.template, new.locale, new.recipient_email, new.params,
        new.expires_at, new.created_at)
       is distinct from
       (old.id, old.org_id, old.notification_key, old.template, old.locale, old.recipient_email, old.params,
        old.expires_at, old.created_at) then
      raise exception 'notification_immutable: the request does not change' using errcode = '23514';
    end if;
    if not ((old.state = 'pending' and new.state in ('sending', 'failed'))
            or (old.state = 'sending' and new.state in ('sending', 'pending', 'sent', 'failed', 'dead_letter'))) then
      raise exception 'notification_transition: % to % is not allowed', old.state, new.state using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.notification_guard() from public;

drop trigger if exists notification_guard on public.notification;
create trigger notification_guard before update on public.notification
  for each row execute function evidgate.notification_guard();
drop trigger if exists notification_set_updated_at_and_version on public.notification;
create trigger notification_set_updated_at_and_version before update on public.notification
  for each row execute function public.set_updated_at_and_version();

alter table public.notification enable row level security;
alter table public.notification force row level security;

drop policy if exists notification_app_tenant on public.notification;
create policy notification_app_tenant on public.notification for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists notification_owner_backfill on public.notification;
create policy notification_owner_backfill on public.notification for all to evidgate_owner
  using (true) with check (true);

-- The app files a request and moves it through the send; nothing but the retention definer removes a row.
revoke all on public.notification from public;
revoke all on public.notification from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.notification to evidgate_app;
grant insert (id, org_id, notification_key, template, locale, recipient_email, params, expires_at)
  on public.notification to evidgate_app;
grant update (state, attempts, provider_message_id, last_error_code, sent_at) on public.notification to evidgate_app;

create table if not exists public.invite_mail_secret (
  id uuid not null default gen_random_uuid(),
  org_id uuid not null,
  membership_id uuid not null,
  invite_version bigint not null,
  sealed_token text not null,
  created_at timestamptz not null default now(),
  constraint invite_mail_secret_pkey primary key (org_id, membership_id),
  -- The tenant key every business table carries; the membership stays the row's identity.
  constraint invite_mail_secret_org_id_key unique (org_id, id),
  constraint invite_mail_secret_membership_fk foreign key (org_id, membership_id)
    references public.membership (org_id, id) on delete cascade,
  constraint invite_mail_secret_version_check check (invite_version >= 1),
  -- Refuses a token stored in the clear.
  constraint invite_mail_secret_sealed_check check (
    char_length(sealed_token) between 1 and 1000 and sealed_token !~ '^evgi_')
);

create index if not exists invite_mail_secret_created_at_idx on public.invite_mail_secret (created_at);

alter table public.invite_mail_secret enable row level security;
alter table public.invite_mail_secret force row level security;

drop policy if exists invite_mail_secret_app_tenant on public.invite_mail_secret;
create policy invite_mail_secret_app_tenant on public.invite_mail_secret for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists invite_mail_secret_owner_backfill on public.invite_mail_secret;
create policy invite_mail_secret_owner_backfill on public.invite_mail_secret for all to evidgate_owner
  using (true) with check (true);

-- evidgate_app is the send path's role: it writes, reads and deletes. No other role holds any privilege.
revoke all on public.invite_mail_secret from public;
revoke all on public.invite_mail_secret from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, delete on public.invite_mail_secret to evidgate_app;
grant insert (id, org_id, membership_id, invite_version, sealed_token) on public.invite_mail_secret to evidgate_app;

-- Revoke, accept, expiry and resend all change the status or the hash, whichever code path does it.
create or replace function evidgate.invite_mail_secret_discard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    delete from public.invite_mail_secret where org_id = new.org_id and membership_id = new.id;
    return null;
  end
  $$;

revoke all on function evidgate.invite_mail_secret_discard() from public;

drop trigger if exists membership_discard_invite_mail_secret on public.membership;
create trigger membership_discard_invite_mail_secret
  after update of status, invite_token_hash on public.membership
  for each row when (new.status <> 'pending' or new.invite_token_hash is distinct from old.invite_token_hash)
  execute function evidgate.invite_mail_secret_discard();

-- The app role cannot read public."user". This answers one column, for a pending invite of the current tenant only.
-- lint: audit-deferred read-only evidgate.invite_recipient_locale
create or replace function evidgate.invite_recipient_locale(p_membership_id uuid) returns text
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select u.preferred_locale
      from public.membership as m
      join public."user" as u on lower(u.email) = lower(m.invited_email)
     where m.id = p_membership_id
       and m.org_id = evidgate.current_org_id()
       and m.status = 'pending'
     order by u.id
     limit 1
  $$;

revoke all on function evidgate.invite_recipient_locale(uuid) from public;
grant execute on function evidgate.invite_recipient_locale(uuid) to evidgate_app;

-- The one maintenance task of the channel: cross-tenant, bounded per call, one audit row per call. The result is the
-- largest of the four counts, so the caller loops while it equals the limit. A row still open a day past its
-- usefulness lost its task (a worker died, or the task spent its attempts first): it ends here. `dead_letter` for a
-- `sending` row, whose last call has no recorded outcome.
create or replace function evidgate.notification_retention(p_limit integer) returns integer
  language plpgsql
  security definer
  set search_path = ''
  as $$
  declare
    v_limit integer := least(greatest(p_limit, 1), 10000);
    v_secrets integer;
    v_ended integer;
    v_blanked integer;
    v_deleted integer;
  begin
    delete from public.invite_mail_secret as s
     using (select b.org_id, b.membership_id
              from public.invite_mail_secret as b
             where b.created_at < now() - interval '24 hours'
             limit v_limit
               for update skip locked) as batch
     where s.org_id = batch.org_id and s.membership_id = batch.membership_id;
    get diagnostics v_secrets = row_count;

    update public.notification as n
       set state = case when n.state = 'sending' then 'dead_letter' else 'failed' end,
           last_error_code = case when n.state = 'sending' then 'outcome_unknown' else 'expired_before_send' end
      from (select b.id
              from public.notification as b
             where b.state in ('pending', 'sending')
               and b.expires_at < now() - interval '24 hours'
             limit v_limit
               for update skip locked) as batch
     where n.id = batch.id;
    get diagnostics v_ended = row_count;

    update public.notification as n
       set recipient_email = null
      from (select b.id
              from public.notification as b
             where b.state in ('sent', 'failed', 'dead_letter')
               and b.recipient_email is not null
               and b.updated_at < now() - interval '30 days'
             limit v_limit
               for update skip locked) as batch
     where n.id = batch.id;
    get diagnostics v_blanked = row_count;

    delete from public.notification as n
     using (select b.id
              from public.notification as b
             where b.created_at < now() - interval '90 days'
             limit v_limit
               for update skip locked) as batch
     where n.id = batch.id;
    get diagnostics v_deleted = row_count;

    insert into public.platform_sweep_audit (actor, action, removed, batch_limit, budget_exhausted)
    values ('evidgate_worker_sched', 'notification.retention', v_secrets + v_deleted, v_limit,
            greatest(v_secrets, v_ended, v_blanked, v_deleted) >= v_limit);

    return greatest(v_secrets, v_ended, v_blanked, v_deleted);
  end
  $$;

revoke all on function evidgate.notification_retention(integer) from public, evidgate_app;
grant execute on function evidgate.notification_retention(integer) to evidgate_worker_sched;
