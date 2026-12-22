-- Merge and split lineage of checklist items, and the indexes of the manual-case source and owner filters.
-- Lineage is append-only: no role updates a row, and only the owner's erasure path deletes one.

create table if not exists public.checklist_item_lineage (
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  from_item_id uuid not null,
  to_item_id uuid not null,
  relation text not null,
  change_id uuid not null,
  batch_id uuid not null,
  created_at timestamptz not null default now(),
  constraint checklist_item_lineage_pkey primary key (id),
  constraint checklist_item_lineage_org_id_key unique (org_id, id),
  constraint checklist_item_lineage_relation_key unique (org_id, project_id, from_item_id, to_item_id, relation, change_id),
  constraint checklist_item_lineage_project_fk foreign key (org_id, project_id)
    references public.project (org_id, id),
  constraint checklist_item_lineage_from_fk foreign key (org_id, project_id, from_item_id)
    references public.checklist_item (org_id, project_id, id),
  constraint checklist_item_lineage_to_fk foreign key (org_id, project_id, to_item_id)
    references public.checklist_item (org_id, project_id, id),
  constraint checklist_item_lineage_change_fk foreign key (org_id, project_id, change_id)
    references public.authoring_change (org_id, project_id, id),
  constraint checklist_item_lineage_relation_check check (relation in ('merged_into', 'split_from')),
  constraint checklist_item_lineage_not_self check (from_item_id <> to_item_id)
);

create index if not exists checklist_item_lineage_from_idx
  on public.checklist_item_lineage (org_id, project_id, from_item_id);
create index if not exists checklist_item_lineage_to_idx
  on public.checklist_item_lineage (org_id, project_id, to_item_id);

create or replace function evidgate.authoring_lineage_immutable() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' and current_user = 'evidgate_owner' then
      return old;
    end if;
    raise exception 'checklist_item_lineage is append-only (%)', tg_op using errcode = '23514';
  end
  $$;

revoke all on function evidgate.authoring_lineage_immutable() from public;

drop trigger if exists checklist_item_lineage_immutable on public.checklist_item_lineage;
create trigger checklist_item_lineage_immutable
  before update or delete on public.checklist_item_lineage
  for each row execute function evidgate.authoring_lineage_immutable();

alter table public.checklist_item_lineage enable row level security;
alter table public.checklist_item_lineage force row level security;

drop policy if exists checklist_item_lineage_app_tenant on public.checklist_item_lineage;
create policy checklist_item_lineage_app_tenant on public.checklist_item_lineage
  for all to evidgate_app
  using (org_id = evidgate.current_org_id())
  with check (org_id = evidgate.current_org_id());

drop policy if exists checklist_item_lineage_owner_backfill on public.checklist_item_lineage;
create policy checklist_item_lineage_owner_backfill on public.checklist_item_lineage
  for all to evidgate_owner
  using (true)
  with check (true);

grant select, insert on public.checklist_item_lineage to evidgate_app;
revoke update, delete, truncate on public.checklist_item_lineage from evidgate_app;
grant select on public.checklist_item_lineage to evidgate_operator;
revoke all on public.checklist_item_lineage from evidgate_worker_sched;

-- The source filter of the manual-case page, in its `(code, id)` order.
create index if not exists manual_test_case_source_idx
  on public.manual_test_case (org_id, project_id, source, code, id)
  where deleted_at is null;

-- The owner filter: the cases one member created, found from their first versions.
create index if not exists authoring_version_case_creator_idx
  on public.authoring_version (org_id, project_id, author_membership_id, entity_id)
  where entity_kind = 'manual_test_case' and version_no = 1;
