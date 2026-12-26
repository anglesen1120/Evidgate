-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringSql.cs:464-468
-- params: org_id:uuid project_id:uuid
select p.case_prefix
  from public.project p
 where p.org_id = @org_id and p.id = @project_id
