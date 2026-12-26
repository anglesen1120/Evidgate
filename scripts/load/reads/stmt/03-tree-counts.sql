-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringNodeReadSql.cs:156-171
-- params: org_id:uuid project_id:uuid ids:uuid[]
select wanted.id                                                                        as node_id,
       (select count(*)
          from public.feature_node c
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.parent_id = wanted.id
           and c.deleted_at is null)                                                    as child_count,
       (select count(*)
          from public.checklist_item i
         where i.org_id = @org_id
           and i.project_id = @project_id
           and i.feature_node_id = wanted.id
           and i.deleted_at is null)                                                    as item_count
  from unnest(@ids::uuid[]) as wanted(id)
