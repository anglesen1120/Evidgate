-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringSql.cs:456-461
-- params: org_id:uuid project_id:uuid
update public.authoring_code_counter
   set next_value = next_value + 1
 where org_id = @org_id and project_id = @project_id and next_value <= 1000000000
returning next_value - 1 as number
