-- source: src/Modules/Evidgate.Modules.Policy/Application/Queries/ListPolicyRevisions.cs:134-142
-- params: org_id:uuid project_id:uuid cursor_revision_no:integer cursor_id:uuid limit:integer
select id, revision_no, hash, state, created_by, created_at, version
  from public.policy_revision
 where org_id = @org_id and project_id = @project_id
   and (revision_no, id) > (@cursor_revision_no::integer, @cursor_id::uuid)
 order by revision_no,
          id
 limit @limit
