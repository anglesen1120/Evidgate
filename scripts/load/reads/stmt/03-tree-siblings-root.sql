-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringNodeReadSql.cs:178-187
-- params: org_id:uuid project_id:uuid
select n.id, n.version
  from public.feature_node n
 where n.org_id = @org_id
   and n.project_id = @project_id
   and n.parent_id is null
   and n.deleted_at is null
 order by n.position,
          n.id
