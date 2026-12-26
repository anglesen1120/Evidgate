-- source: src/Modules/Evidgate.Modules.Policy/Application/PolicyRevisionStore.cs:443-448
-- params: org_id:uuid project_id:uuid hash:text
select r.id, r.revision_no, r.state, r.created_by, r.created_at, r.version, r.body::text as body
  from public.policy_revision r
  join public.project p on p.org_id = r.org_id and p.id = r.project_id and p.status <> 'deleted'
 where r.org_id = @org_id and r.project_id = @project_id and r.hash = @hash
