-- source: src/Modules/Evidgate.Modules.Policy/Application/PolicyRevisionStore.cs:412-427
-- params: org_id:uuid project_id:uuid hash:text
select same.id as existing_id, same.revision_no as existing_no,
       same.body::text as existing_body,
       same.state as existing_state, same.created_by as existing_created_by,
       same.created_at as existing_created_at, same.version as existing_version,
       (select coalesce(max(revision_no), 0) + 1 from public.policy_revision
         where org_id = @org_id and project_id = @project_id) as next_no,
       (select id from public.policy_revision
         where org_id = @org_id and project_id = @project_id
         order by revision_no desc
         limit 1) as head_id
  from (select 1) as one
  left join lateral (
        select id, revision_no, body::text as body, state, created_by, created_at, version from public.policy_revision
         where org_id = @org_id and project_id = @project_id and hash = @hash) as same on true
