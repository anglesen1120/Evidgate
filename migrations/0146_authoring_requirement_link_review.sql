-- 0146_authoring_requirement_link_review.sql
-- Why: a stale link (pinned to an older requirement version than the head) can be dismissed only by a reasoned,
--   attributable review of that exact pin against the exact head version. Staleness itself stays derived, never
--   stored; the review is an append-only record that a later head version reopens by construction.
-- What: public.requirement_link_review, one row per (link, pinned version, reviewed head version). FORCE RLS,
--   SELECT + INSERT only for the app role, UPDATE/DELETE refused by trigger for every role but the owner erasure
--   path, composite keys to project, requirement, both versions and membership.
-- Order: after 0145; the migrator refuses a gap, so apply on a tree that holds every number up to 0145.
-- Lock: only a new table is created; the 5 s lock_timeout makes a blocked deploy fail instead of queueing.
-- Why no foreign key on link_id: a review outlives its link. An unlink removes the requirement_link row and a
--   relink reuses the same link_id with a new pin, so a key there would cascade the review away or block the
--   unlink; the identity of the pin and the head is what the review vouches for, and both are keyed.
-- Why the reason CHECK is on the trimmed NFC text: the writer normalises before insert, the constraint only
--   refuses a blank or oversized value from any other writer (char_length counts code points, like the UI counter).
-- Purge order for the owner erasure path: requirement_link_review rows first, then requirement_link,
--   requirement_version, requirement, membership and project; every key here is immediate.
set local lock_timeout = '5s';

create table if not exists public.requirement_link_review (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  requirement_id uuid not null,
  -- No FK on purpose: see the header. link_id stays a plain uuid naming the link that was reviewed.
  link_id uuid not null,
  pinned_version_id uuid not null,
  reviewed_version_id uuid not null,
  reason text not null,
  -- Nullable: a CI or agent principal has no membership row, and MATCH SIMPLE then leaves the key unenforced.
  reviewed_by_membership_id uuid,
  reviewed_at timestamptz not null default now(),
  constraint requirement_link_review_pkey primary key (id),
  constraint requirement_link_review_org_id_key unique (org_id, id),
  constraint requirement_link_review_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint requirement_link_review_requirement_fk foreign key (org_id, project_id, requirement_id)
    references public.requirement (org_id, project_id, id),
  -- Names the requirement too, so each pinned version provably belongs to the reviewed requirement.
  constraint requirement_link_review_pinned_version_fk foreign key (org_id, requirement_id, pinned_version_id)
    references public.requirement_version (org_id, requirement_id, id),
  constraint requirement_link_review_reviewed_version_fk foreign key (org_id, requirement_id, reviewed_version_id)
    references public.requirement_version (org_id, requirement_id, id),
  constraint requirement_link_review_membership_fk foreign key (org_id, reviewed_by_membership_id)
    references public.membership (org_id, id),
  -- One review per link and (pinned, reviewed) version pair: a repeat answers the existing row.
  constraint requirement_link_review_key
    unique (org_id, requirement_id, link_id, pinned_version_id, reviewed_version_id),
  constraint requirement_link_review_reason_check
    check (char_length(reason) between 1 and 500 and btrim(reason) <> ''),
  constraint requirement_link_review_distinct_check check (pinned_version_id <> reviewed_version_id)
);

-- The requirement key's lookup when a requirement is purged; the coverage read uses the unique key.
create index if not exists requirement_link_review_requirement_idx
  on public.requirement_link_review (org_id, project_id, requirement_id, link_id);

-- Lookups of the composite keys when a version or a membership is purged.
create index if not exists requirement_link_review_pinned_idx
  on public.requirement_link_review (org_id, requirement_id, pinned_version_id);

create index if not exists requirement_link_review_reviewed_idx
  on public.requirement_link_review (org_id, requirement_id, reviewed_version_id);

create index if not exists requirement_link_review_member_idx
  on public.requirement_link_review (org_id, reviewed_by_membership_id)
  where reviewed_by_membership_id is not null;

-- Append-only for every role: UPDATE raises always, DELETE raises except for the owner erasure path
-- (current_user is evidgate_owner inside an owner-owned purge function), like requirement_version.
create or replace function evidgate.requirement_link_review_immutable() returns trigger
  language plpgsql
  as $$
  begin
    if tg_op = 'UPDATE' then
      raise exception 'requirement_link_review_immutable: a link review is append-only (UPDATE)'
        using errcode = '23514';
    elsif current_user <> 'evidgate_owner' then
      raise exception 'requirement_link_review_immutable: only the owner erasure path deletes a review (DELETE)'
        using errcode = '23514';
    end if;
    return old;
  end
  $$;

revoke all on function evidgate.requirement_link_review_immutable() from public;
grant execute on function evidgate.requirement_link_review_immutable() to evidgate_app;

drop trigger if exists requirement_link_review_immutable on public.requirement_link_review;
create trigger requirement_link_review_immutable
  before update or delete on public.requirement_link_review
  for each row execute function evidgate.requirement_link_review_immutable();

-- Row level security: ENABLE + FORCE, the tenant policy for the app role and the owner policy the erasure
-- path needs (FORCE binds the owner, so without it the purge would delete zero rows without failing).
alter table public.requirement_link_review enable row level security;
alter table public.requirement_link_review force row level security;

drop policy if exists requirement_link_review_tenant on public.requirement_link_review;
create policy requirement_link_review_tenant on public.requirement_link_review
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists requirement_link_review_owner_backfill on public.requirement_link_review;
create policy requirement_link_review_owner_backfill on public.requirement_link_review
  for all to evidgate_owner using (true) with check (true);

-- Grants: 0001's default privileges give the app role full DML on every new table, so the revoke comes first.
revoke update, delete, truncate on public.requirement_link_review from evidgate_app;
grant select, insert on public.requirement_link_review to evidgate_app;
revoke all on public.requirement_link_review from evidgate_operator;
revoke all on public.requirement_link_review from evidgate_worker_sched;
