-- source: src/Modules/Evidgate.Modules.Authoring/Application/AuthoringCodeAllocator.cs:417-425
-- params: id:uuid org_id:uuid project_id:uuid min_next_value:bigint
insert into public.authoring_code_counter as c (id, org_id, project_id, next_value)
select @id::uuid, @org_id::uuid, @project_id::uuid, @min_next_value::bigint
 where @min_next_value between 1 and 1000000001
on conflict (org_id, project_id) do update
   set next_value = greatest(c.next_value, excluded.next_value)
 where excluded.next_value <= 1000000001
returning next_value
