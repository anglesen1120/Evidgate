-- 0149_authoring_tracker_item_link.sql
-- Why: an open tracker bug is only actionable on a manual or automated test case when a row says so. The link is an
--   assertion by an author (one bug to exactly one case of the same project), never derived from keys or paths.
--   The cache of tracker items also needs a title and the status a sync last read, so the bug list and links can show
--   them without a provider call.
-- What: public.tracker_item_link (one target: manual_test_case_id or test_case_id, unique nulls not distinct,
--   composite tenant keys, same-project trigger for test_case, non-bug trigger), tracker_item.title (NFC, 1..200)
--   and tracker_item.is_open (null until a sync reads the status), FORCE RLS, minimal grants.
-- Order: after 0145; the migrator refuses a gap, so 0146-0148 must land first.
-- Lock: one new table and two nullable columns on tracker_item; lock_timeout 5 s stops a deploy that queues behind a
--   writer instead of blocking.
-- Purge order for the owner erasure path: tracker_item_link rows first, then requirement.tracker_item_id is cleared
--   (or requirements deleted), then tracker_item, manual_test_case, test_case and tracker_connection. Every key here
--   is immediate.
set local lock_timeout = '5s';

alter table public.tracker_item add column if not exists title text;
alter table public.tracker_item add column if not exists is_open boolean;

alter table public.tracker_item drop constraint if exists tracker_item_title_check;
alter table public.tracker_item add constraint tracker_item_title_check
  check (title is null or (char_length(title) between 1 and 200 and title = normalize(title, NFC)));

-- The app writes these two cache columns on every import of the issue.
grant update (title, is_open) on public.tracker_item to evidgate_app;

-- The bug list reads a project's live bug items oldest first.
create index if not exists tracker_item_bug_list_idx
  on public.tracker_item (org_id, project_id, created_at, id)
  where kind = 'bug' and removed_at is null;

create table if not exists public.tracker_item_link (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  tracker_item_id uuid not null,
  manual_test_case_id uuid,
  test_case_id uuid,
  -- Nullable: a CI or agent principal has no membership row, and MATCH SIMPLE then leaves the key unenforced.
  linked_by_membership_id uuid,
  created_at timestamptz not null default now(),
  constraint tracker_item_link_pkey primary key (id),
  constraint tracker_item_link_org_id_key unique (org_id, id),
  constraint tracker_item_link_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint tracker_item_link_item_fk foreign key (org_id, project_id, tracker_item_id)
    references public.tracker_item (org_id, project_id, id),
  constraint tracker_item_link_case_fk foreign key (org_id, project_id, manual_test_case_id)
    references public.manual_test_case (org_id, project_id, id),
  -- test_case has no (org_id, project_id, id) key, so same-project is the trigger below (the 0063 shape).
  constraint tracker_item_link_catalog_fk foreign key (org_id, test_case_id)
    references public.test_case (org_id, id),
  constraint tracker_item_link_membership_fk foreign key (org_id, linked_by_membership_id)
    references public.membership (org_id, id),
  constraint tracker_item_link_one_target_check
    check (num_nonnulls(manual_test_case_id, test_case_id) = 1),
  constraint tracker_item_link_target_key
    unique nulls not distinct (org_id, project_id, tracker_item_id, manual_test_case_id, test_case_id)
);

-- Lookups of one case's links (both target kinds), of one item's links, and of the composite keys on purge.
create index if not exists tracker_item_link_manual_case_idx
  on public.tracker_item_link (org_id, project_id, manual_test_case_id, id)
  where manual_test_case_id is not null;

create index if not exists tracker_item_link_case_idx
  on public.tracker_item_link (org_id, project_id, test_case_id, id)
  where test_case_id is not null;

create index if not exists tracker_item_link_item_idx
  on public.tracker_item_link (org_id, project_id, tracker_item_id);

create index if not exists tracker_item_link_catalog_idx
  on public.tracker_item_link (org_id, test_case_id);

create index if not exists tracker_item_link_member_idx
  on public.tracker_item_link (org_id, linked_by_membership_id)
  where linked_by_membership_id is not null;

-- The reference guard: the test case must belong to the same project (like manual_case_link_same_project), and the
-- tracker item must be a bug. Existence and tenant are left to the foreign keys.
create or replace function evidgate.tracker_item_link_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if new.test_case_id is not null
       and exists (select 1 from public.test_case c
                    where c.org_id = new.org_id and c.id = new.test_case_id and c.project_id <> new.project_id)
       and exists (select 1 from public.project p where p.org_id = new.org_id and p.id = new.project_id) then
      raise exception 'cross_project_reference: the test case belongs to another project' using errcode = '23514';
    end if;

    if exists (select 1 from public.tracker_item i
                where i.org_id = new.org_id and i.project_id = new.project_id
                  and i.id = new.tracker_item_id and i.kind <> 'bug') then
      raise exception 'tracker_item_link_guard: only a bug item can be linked' using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.tracker_item_link_guard() from public;
grant execute on function evidgate.tracker_item_link_guard() to evidgate_app;

drop trigger if exists tracker_item_link_guard on public.tracker_item_link;
create trigger tracker_item_link_guard
  before insert on public.tracker_item_link
  for each row execute function evidgate.tracker_item_link_guard();

-- Row level security: ENABLE + FORCE, the tenant policy for the app role and the owner policy the erasure
-- path needs (FORCE binds the owner, so without it the purge would delete zero rows without failing).
alter table public.tracker_item_link enable row level security;
alter table public.tracker_item_link force row level security;

drop policy if exists tracker_item_link_tenant on public.tracker_item_link;
create policy tracker_item_link_tenant on public.tracker_item_link
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists tracker_item_link_owner_backfill on public.tracker_item_link;
create policy tracker_item_link_owner_backfill on public.tracker_item_link
  for all to evidgate_owner using (true) with check (true);

-- Grants: 0001's default privileges give the app role full DML on every new table, so the revoke comes first.
revoke update on public.tracker_item_link from evidgate_app;
grant select, insert, delete on public.tracker_item_link to evidgate_app;
revoke all on public.tracker_item_link from evidgate_operator;
revoke all on public.tracker_item_link from evidgate_worker_sched;
