-- source: src/Modules/Evidgate.Modules.Authoring/Application/AuthoringCodeAllocator.cs:401-408
-- params: id:uuid org_id:uuid project_id:uuid n:bigint
insert into public.authoring_code_counter as c (id, org_id, project_id, next_value)
values (@id, @org_id, @project_id, @n + 1)
on conflict (org_id, project_id) do update
   set next_value = c.next_value + @n
 where c.next_value <= 1000000001 - @n
returning next_value - @n as number
