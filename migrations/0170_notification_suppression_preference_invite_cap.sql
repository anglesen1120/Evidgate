-- 0170_notification_suppression_preference_invite_cap.sql
-- Why: mail to an address that bounced permanently or complained must stop, an organisation can turn its quota
--   warnings off, and invite mail needs a cap that parallel requests cannot pass.
-- What: public.email_suppression (platform scope, keyed hash of the address only; reached through
--   evidgate_resolve.email_is_suppressed and email_suppression_record, lifted by the owner-only
--   evidgate.email_suppression_lift); public.notification_preference and public.invite_mail_admission (tenant
--   scope); evidgate.invite_mail_admit (3 mails per invited address and 50 per organisation in 24 hours); the
--   `suppressed` terminal state of public.notification.
-- The app role records a suppression because the signed webhook is checked in the Api; it cannot read the table,
--   change a row or lift one.
-- Order: after 0169; the migrator refuses a gap in the numbering.
-- Lock: three new tables; public.notification is altered under ACCESS EXCLUSIVE for two CHECK scans and an index
--   rebuild (the table is empty while mail is off); lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: drop the three tables and the functions this file creates; restore the 0166 CHECKs, guard, blank index
--   and retention function after no row is `suppressed`.
set local lock_timeout = '5s';

alter table public.notification
  drop constraint if exists notification_state_check,
  drop constraint if exists notification_recipient_check,
  add constraint notification_state_check
    check (state in ('pending', 'sending', 'sent', 'failed', 'dead_letter', 'suppressed')),
  add constraint notification_recipient_check check (
    case when recipient_email is null then state in ('sent', 'failed', 'dead_letter', 'suppressed')
         else char_length(recipient_email) between 3 and 320
              and recipient_email !~ '[\u0001-\u0020\u007f-\u009f<>,;]'
              and recipient_email like '_%@_%'
    end);

drop index if exists public.notification_blank_due_idx;
create index if not exists notification_blank_due_idx on public.notification (updated_at)
  where state in ('sent', 'failed', 'dead_letter', 'suppressed') and recipient_email is not null;

create or replace function evidgate.notification_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if old.state in ('sent', 'failed', 'dead_letter', 'suppressed') then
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
    if not ((old.state = 'pending' and new.state in ('sending', 'failed', 'suppressed'))
            or (old.state = 'sending'
                and new.state in ('sending', 'pending', 'sent', 'failed', 'dead_letter', 'suppressed'))) then
      raise exception 'notification_transition: % to % is not allowed', old.state, new.state using errcode = '23514';
    end if;
    return new;
  end
  $$;

revoke all on function evidgate.notification_guard() from public;

-- As in 0166, with `suppressed` rows blanked like the other terminal states.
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
             where b.state in ('sent', 'failed', 'dead_letter', 'suppressed')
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

-- One row per address the platform no longer mails. `address_hash` is an HMAC under a deployment pepper, never the
-- address; the row is its own record of what suppressed it and when.
create table if not exists public.email_suppression (
  address_hash bytea not null,
  reason text not null,
  provider_event_id text not null,
  payload_hash bytea not null,
  created_at timestamptz not null default now(),
  constraint email_suppression_pkey primary key (address_hash),
  constraint email_suppression_event_key unique (provider_event_id),
  constraint email_suppression_address_hash_check check (octet_length(address_hash) = 32),
  constraint email_suppression_payload_hash_check check (octet_length(payload_hash) = 32),
  constraint email_suppression_reason_check check (reason in ('bounce', 'complaint')),
  constraint email_suppression_event_check check (
    char_length(provider_event_id) between 1 and 200 and provider_event_id !~ '[\u0001-\u001f\u007f-\u009f]')
);

alter table public.email_suppression enable row level security;
alter table public.email_suppression force row level security;

drop policy if exists email_suppression_owner on public.email_suppression;
create policy email_suppression_owner on public.email_suppression for all to evidgate_owner
  using (true) with check (true);

revoke all on public.email_suppression from public;
revoke all on public.email_suppression from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;

-- lint: audit-deferred read-only evidgate_resolve.email_is_suppressed
create or replace function evidgate_resolve.email_is_suppressed(p_address_hash bytea) returns boolean
  language sql
  stable
  security definer
  set search_path = ''
  as $$
    select exists (select 1 from public.email_suppression as s where s.address_hash = p_address_hash)
  $$;

revoke all on function evidgate_resolve.email_is_suppressed(bytea) from public;
grant execute on function evidgate_resolve.email_is_suppressed(bytea) to evidgate_app;

-- `recorded`, `duplicate` (the event or the address is already there) or `conflict` (the event id came back with a
-- different body). The provider is the actor and there is no organisation: the row carries the event, reason and time.
-- lint: audit-deferred suppression-row-is-the-record evidgate_resolve.email_suppression_record
create or replace function evidgate_resolve.email_suppression_record(
  p_address_hash bytea,
  p_reason text,
  p_event_id text,
  p_payload_hash bytea) returns text
  language plpgsql
  security definer
  set search_path = ''
  as $$
  declare
    v_rows integer;
  begin
    insert into public.email_suppression (address_hash, reason, provider_event_id, payload_hash)
    values (p_address_hash, p_reason, p_event_id, p_payload_hash)
    on conflict do nothing;
    get diagnostics v_rows = row_count;
    if v_rows = 1 then
      return 'recorded';
    end if;
    if exists (select 1 from public.email_suppression as s
                where s.provider_event_id = p_event_id and s.payload_hash <> p_payload_hash) then
      return 'conflict';
    end if;
    return 'duplicate';
  end
  $$;

revoke all on function evidgate_resolve.email_suppression_record(bytea, text, text, bytea) from public;
grant execute on function evidgate_resolve.email_suppression_record(bytea, text, text, bytea) to evidgate_app;

-- Run by the database owner only (docs/runbooks/notification-email.md). `p_actor` names who asked.
create or replace function evidgate.email_suppression_lift(p_address_hash bytea, p_actor uuid) returns boolean
  language plpgsql
  security definer
  set search_path = ''
  as $$
  declare
    v_rows integer;
  begin
    delete from public.email_suppression where address_hash = p_address_hash;
    get diagnostics v_rows = row_count;
    if v_rows = 0 then
      return false;
    end if;
    insert into public.platform_operator_audit (actor, action)
    values (p_actor, 'email.suppression.lifted');
    return true;
  end
  $$;

revoke all on function evidgate.email_suppression_lift(bytea, uuid) from public, evidgate_app;

-- Which optional mail an organisation turned off. Only quota warnings are optional: invite, support-access and
-- sign-in mail cannot be turned off.
create table if not exists public.notification_preference (
  id uuid not null default gen_random_uuid(),
  org_id uuid not null,
  category text not null,
  enabled boolean not null,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now(),
  version integer not null default 1,
  constraint notification_preference_pkey primary key (id),
  constraint notification_preference_org_id_key unique (org_id, id),
  constraint notification_preference_org_category_key unique (org_id, category),
  constraint notification_preference_org_fk foreign key (org_id) references public.organization (id) on delete cascade,
  constraint notification_preference_category_check check (category in ('quota_warning'))
);

drop trigger if exists notification_preference_set_updated_at_and_version on public.notification_preference;
create trigger notification_preference_set_updated_at_and_version before update on public.notification_preference
  for each row execute function public.set_updated_at_and_version();

alter table public.notification_preference enable row level security;
alter table public.notification_preference force row level security;

drop policy if exists notification_preference_app_tenant on public.notification_preference;
create policy notification_preference_app_tenant on public.notification_preference for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists notification_preference_owner_backfill on public.notification_preference;
create policy notification_preference_owner_backfill on public.notification_preference for all to evidgate_owner
  using (true) with check (true);

revoke all on public.notification_preference from public;
revoke all on public.notification_preference
  from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select on public.notification_preference to evidgate_app;
grant insert (id, org_id, category, enabled) on public.notification_preference to evidgate_app;
grant update (enabled) on public.notification_preference to evidgate_app;

-- One row per invite mail admitted in the last 24 hours; older rows of the organisation go on its next admission.
create table if not exists public.invite_mail_admission (
  id uuid not null default gen_random_uuid(),
  org_id uuid not null,
  recipient_hash bytea not null,
  created_at timestamptz not null default now(),
  constraint invite_mail_admission_pkey primary key (id),
  constraint invite_mail_admission_org_id_key unique (org_id, id),
  constraint invite_mail_admission_org_fk foreign key (org_id) references public.organization (id) on delete cascade,
  constraint invite_mail_admission_hash_check check (octet_length(recipient_hash) = 32)
);

create index if not exists invite_mail_admission_org_created_idx on public.invite_mail_admission (org_id, created_at);

alter table public.invite_mail_admission enable row level security;
alter table public.invite_mail_admission force row level security;

drop policy if exists invite_mail_admission_app_tenant on public.invite_mail_admission;
create policy invite_mail_admission_app_tenant on public.invite_mail_admission for all to evidgate_app
  using (org_id = evidgate.current_org_id()) with check (org_id = evidgate.current_org_id());
drop policy if exists invite_mail_admission_owner_backfill on public.invite_mail_admission;
create policy invite_mail_admission_owner_backfill on public.invite_mail_admission for all to evidgate_owner
  using (true) with check (true);

revoke all on public.invite_mail_admission from public;
revoke all on public.invite_mail_admission
  from evidgate_app, evidgate_operator, evidgate_worker, evidgate_worker_sched;
grant select, delete on public.invite_mail_admission to evidgate_app;
grant insert (id, org_id, recipient_hash) on public.invite_mail_admission to evidgate_app;

-- The count and the insert run under the organisation's lock, so parallel requests cannot pass either cap. False:
-- the caller sends no mail.
create or replace function evidgate.invite_mail_admit(p_recipient text) returns boolean
  language plpgsql
  set search_path = ''
  as $$
  declare
    v_org uuid := evidgate.current_org_id();
    v_hash bytea := sha256(convert_to(lower(btrim(p_recipient)), 'UTF8'));
    v_total bigint;
    v_same bigint;
  begin
    if v_org is null then
      raise exception 'invite_mail_admit: no tenant' using errcode = '42501';
    end if;
    perform pg_advisory_xact_lock(hashtext('evidgate.invite_mail'), hashtext(v_org::text));
    delete from public.invite_mail_admission
     where org_id = v_org and created_at <= now() - interval '24 hours';
    select count(*), count(*) filter (where recipient_hash = v_hash)
      into v_total, v_same
      from public.invite_mail_admission
     where org_id = v_org;
    if v_same >= 3 or v_total >= 50 then
      return false;
    end if;
    insert into public.invite_mail_admission (org_id, recipient_hash) values (v_org, v_hash);
    return true;
  end
  $$;

revoke all on function evidgate.invite_mail_admit(text) from public;
grant execute on function evidgate.invite_mail_admit(text) to evidgate_app;
