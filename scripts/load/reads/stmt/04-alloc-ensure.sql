-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringSql.cs:445-449
-- params: id:uuid org_id:uuid project_id:uuid
insert into public.authoring_code_counter (id, org_id, project_id)
values (@id, @org_id, @project_id)
on conflict (org_id, project_id) do nothing
