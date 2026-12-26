-- Row: authoring-version timeline filters `source` and `actor` have no index. docs/status-carried.md:81.
-- Source (stmt/05-*.sql): AuthoringVersionReadSql TimelinePage :75-89, EntityKindPage :98-113, EntityPage :119-134.
--   The row cites :72,95,116 (a few lines off; same three statements). First page cursor = the sentinel pair of
--   AuthoringVersionCursor.cs:50-54; take 201 = max page 200 plus one.
-- Size [INFERENCE]: 20,000 versions in a pilot project (1,500 cases and their items, about 10 versions each), 3
--   neighbour tenants of the same size; sensitivity one project of 200,000. Sources manual 90 %, ai 9.9 %,
--   import 0.1 %; a second actor 10 %, a third 0.1 %.
-- Note: the 200-row cap bounds rows RETURNED. A filter matching fewer rows makes the index walk the whole project.
-- Verdict [INFERENCE]: close if the rare and absent filter cases are <= 50 ms median at 20,000. Keep (index in a
--   later change) if not; the 200,000 numbers are the growth trigger to record either way.
select reads.tenant(t) from unnest(array['t0', 'n1', 'n2', 'n3']) as t \g /dev/null
insert into public.project (id, org_id, name, slug, case_prefix)
values (reads.id('project-wide'), reads.id('org-t0'), 'load wide', 'load-wide', 'WIDE');
insert into public.membership (id, org_id, invited_email)
select reads.id('actor-' || t || a), reads.id('org-' || t), 'actor' || a || '-' || t || '@load.invalid'
  from unnest(array['t0', 'n1', 'n2', 'n3']) as t, generate_series(1, 3) as a;
select greatest((20000 * :scale)::int, 2000) as versions, greatest((200000 * :scale)::int, 4000) as wide_versions \gset

insert into public.authoring_version
  (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source,
   author_membership_id, created_at)
select uuidv7(), reads.id('org-' || s.tenant), reads.id(s.project),
       (array['feature_node', 'checklist_item', 'manual_test_case', 'checklist_item', 'manual_test_case'])[(g / 10) % 5 + 1],
       reads.id(s.project || 'entity' || (g / 10)), g % 10 + 1, uuidv7(), 'update', '{"title":"synthetic"}',
       reads.sha(s.project || g),
       case when g % 997 = 7 then 'import' when g % 10 = 3 then 'ai' else 'manual' end,
       reads.id('actor-' || s.tenant || case when g % 991 = 11 then 3 when g % 10 = 5 then 2 else 1 end),
       now() - interval '90 days' + g * (interval '90 days' / s.versions)
  from (values ('t0', 'project-t0', :versions), ('t0', 'project-wide', :wide_versions), ('n1', 'project-n1', :versions),
               ('n2', 'project-n2', :versions), ('n3', 'project-n3', :versions)) as s(tenant, project, versions),
       generate_series(1, s.versions) as g;
analyze public.organization, public.project, public.membership, public.authoring_version;

select reads.id('org-t0') as org, reads.id('project-t0') as project, reads.id('project-wide') as wide,
       reads.id('actor-t02') as actor_some, reads.id('actor-t03') as actor_rare, reads.id('nobody') as actor_none,
       reads.id('project-t0entity1') as entity, '9999-12-31 23:59:59+00' as first_at,
       'ffffffff-ffff-ffff-ffff-ffffffffffff' as first_id, (now() - interval '7 days')::text as week_ago \gset

--@read timeline no filter, 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, null, null, null, null, 201)
--@read timeline source=ai, 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, 'ai', null, null, null, 201)
--@read timeline source=import (rare), 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, 'import', null, null, null, 201)
--@read timeline actor 10 percent, 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, null, :'actor_some', null, null, 201)
--@read timeline actor rare, 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, null, :'actor_rare', null, null, 201)
--@read timeline actor absent, 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, null, :'actor_none', null, null, 201)
--@read timeline actor absent, last 7 days, 20k | execute s_05_version_timeline(:'org', :'project', :'first_at', :'first_id', null, null, :'actor_none', :'week_ago', null, 201)
--@read kind=checklist_item source=import, 20k | execute s_05_version_entity_kind(:'org', :'project', :'first_at', :'first_id', 'checklist_item', null, 'import', null, null, null, 201)
--@read one entity source=ai, 20k | execute s_05_version_entity(:'org', :'project', :'first_at', :'first_id', 'checklist_item', :'entity', 'ai', null, null, null, 201)
--@read timeline no filter, 200k | execute s_05_version_timeline(:'org', :'wide', :'first_at', :'first_id', null, null, null, null, null, 201)
--@read timeline source=import (rare), 200k | execute s_05_version_timeline(:'org', :'wide', :'first_at', :'first_id', null, 'import', null, null, null, 201)
--@read timeline actor absent, 200k | execute s_05_version_timeline(:'org', :'wide', :'first_at', :'first_id', null, null, :'actor_none', null, null, 201)
--@read kind=checklist_item source=import, 200k | execute s_05_version_entity_kind(:'org', :'wide', :'first_at', :'first_id', 'checklist_item', null, 'import', null, null, null, 201)
