-- source: src/Modules/Evidgate.Modules.Policy/Application/Queries/GetPolicyRevision.cs:113-118
-- params: id:uuid
select r.id, r.project_id, r.revision_no, r.hash, r.body::text as body, r.state, r.created_by, r.created_at, r.version
  from public.policy_revision r
  join public.project p on p.org_id = r.org_id and p.id = r.project_id and p.status <> 'deleted'
 where r.id = @id
