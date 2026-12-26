-- source: src/Modules/Evidgate.Modules.Authoring/Application/AuthoringCodeAllocator.cs:48-48
-- params: org_id:text
select set_config('evidgate.org_id', @org_id, true)
