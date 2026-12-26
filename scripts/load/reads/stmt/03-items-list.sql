-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringChecklistReadSql.cs:20-41
-- params: org_id:uuid project_id:uuid node_id:uuid state:text priority:text after_position:integer after_id:uuid take:integer
select i.id as "ItemId",
       i.feature_node_id as "NodeId",
       i.title as "Title",
       i.description as "Description",
       i.priority as "Priority",
       i.state as "State",
       i.source as "Source",
       i.position as "Position",
       i.version as "Version"
from checklist_item i
where i.org_id = @org_id
  and i.project_id = @project_id
  and i.deleted_at is null
  and (@node_id::uuid is null or i.feature_node_id = @node_id::uuid)
  and (@state::text is null or i.state = @state::text)
  and (@priority::text is null or i.priority = @priority::text)
  and (@after_position::integer is null
       or (i.position, i.id) > (@after_position::integer, @after_id::uuid))
order by i.position, i.id
limit @take
