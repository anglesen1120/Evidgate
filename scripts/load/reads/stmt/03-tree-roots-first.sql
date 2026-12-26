-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringNodeReadSql.cs:73-83
-- fragment: NodeColumns=src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringNodeReadSql.cs:201-203
-- params: org_id:uuid project_id:uuid limit:integer
select n.id, n.parent_id, n.kind, n.title, n.position, n.version
  from public.feature_node n
 where n.org_id = @org_id
   and n.project_id = @project_id
   and n.parent_id is null
   and n.deleted_at is null
 order by n.position,
          n.id
 limit @limit
