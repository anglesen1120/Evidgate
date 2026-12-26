-- source: src/Modules/Evidgate.Modules.Policy/Application/PolicyRevisionStore.cs:430-436
-- params: id:uuid org_id:uuid project_id:uuid revision_no:integer hash:text body:text state:text created_by:uuid
insert into public.policy_revision
       (id, org_id, project_id, revision_no, hash, body, state, created_by)
values (@id, @org_id, @project_id, @revision_no, @hash, @body::jsonb, @state, @created_by)
on conflict (org_id, project_id, hash) do nothing
returning id, revision_no, state, created_by, created_at, version, body::text as body
