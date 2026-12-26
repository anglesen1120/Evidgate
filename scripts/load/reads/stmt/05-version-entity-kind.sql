-- source: src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringVersionReadSql.cs:98-113
-- fragment: Columns=src/Modules/Evidgate.Modules.Authoring/Infrastructure/Persistence/AuthoringVersionReadSql.cs:60-63
-- params: org_id:uuid project_id:uuid cursor_created_at:timestamptz cursor_id:uuid entity_kind:text entity_id:uuid source:text actor:uuid from_at:timestamptz to_at:timestamptz take:integer
select v.id as version_id, v.entity_kind, v.entity_id, v.version_no, v.batch_id, v.change_kind,
v.content_hash, v.source, v.author_membership_id as author, v.reason, v.ai_run_id, v.created_at
  from public.authoring_version v
 where v.org_id = @org_id
   and v.project_id = @project_id
   and (v.created_at, v.id) < (@cursor_created_at::timestamptz, @cursor_id::uuid)
   and v.entity_kind = @entity_kind
   and (@entity_id::uuid is null or v.entity_id = @entity_id)
   and (@source::text is null or v.source = @source)
   and (@actor::uuid is null or v.author_membership_id = @actor)
   and v.created_at >= coalesce(@from_at::timestamptz, '-infinity'::timestamptz)
   and v.created_at < coalesce(@to_at::timestamptz, 'infinity'::timestamptz)
 order by v.created_at desc,
          v.id desc
 limit @take
