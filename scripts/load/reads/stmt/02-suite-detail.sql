-- source: src/Modules/Evidgate.Modules.Catalog/Infrastructure/Persistence/SuiteReadSql.cs:123-142
-- params: revision_id:uuid
select r.id, r.suite_id, s.project_id, r.revision_no, r.revision_hash, r.status,
       r.platform, r.level, r.purpose,
       r.shard_strategy::text as shard_strategy, r.retry_policy::text as retry_policy,
       r.environment_requirements::text as environment_requirements, r.created_at,
       (select coalesce(jsonb_agg(jsonb_build_object(
                  'id', m.id, 'case_revision_id', m.case_revision_id, 'variant_hash', v.variant_hash,
                  'params', v.params, 'required', m.required, 'ordinal', m.ordinal) order by m.ordinal), '[]'::jsonb)::text
          from public.suite_member m
          join public.variant v on v.org_id = m.org_id and v.id = m.variant_id
         where m.org_id = r.org_id and m.suite_revision_id = r.id) as members_json,
       (select coalesce(jsonb_agg(jsonb_build_object(
                  'parent_member_id', d.parent_member_id, 'child_member_id', d.child_member_id)
                order by d.parent_member_id, d.child_member_id), '[]'::jsonb)::text
          from public.case_dependency d
         where d.org_id = r.org_id and d.suite_revision_id = r.id) as edges_json
  from public.suite_revision r
  join public.suite s on s.org_id = r.org_id and s.id = r.suite_id
 where r.id = @revision_id
