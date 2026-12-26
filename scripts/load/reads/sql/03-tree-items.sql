-- Row: GET /tree order tag and the unfiltered item list (OI-13-131). docs/status-carried.md:83.
-- Source (stmt/03-*.sql): AuthoringNodeReadSql pages, Counts and SiblingVersions*; AuthoringChecklistReadSql.List.
--   The row cites NodeTreeQueries.cs:197 for the order read; it is now NodeTreeQueries.cs:177-180.
-- Size: 1,000 live siblings = NodeLimits.MaximumSiblingsPerGroup (NodeLimits.cs:32); pages 51 and 201 = default and
--   max limit plus one (AuthoringEndpointSupport.cs:79,82). Items [INFERENCE]: 1,500 per project (one per automated
--   test at the top of the O1 suite size); sensitivity 10,000. 3 neighbour tenants with 200 nodes and 1,500 items.
-- Verdict [INFERENCE: no read budget exists]: close the order tag if the sibling read over 1,000 is <= 10 ms median;
--   close the item list if the unfiltered pages are <= 10 ms median at 1,500 items and <= 50 ms at 10,000. Keep (an
--   index or a stored order tag in a later change) otherwise.
select reads.tenant(t) from unnest(array['t0', 'n1', 'n2', 'n3']) as t \g /dev/null
insert into public.project (id, org_id, name, slug, case_prefix)
values (reads.id('project-wide'), reads.id('org-t0'), 'load wide', 'load-wide', 'WIDE');
select greatest((1000 * :scale)::int, 210) as siblings, greatest((1500 * :scale)::int, 210) as items,
       greatest((10000 * :scale)::int, 420) as wide_items \gset

create temp table spec as
select * from (values ('t0', 'project-t0', :siblings, :items), ('t0', 'project-wide', 200, :wide_items),
                      ('n1', 'project-n1', 200, :items), ('n2', 'project-n2', 200, :items),
                      ('n3', 'project-n3', 200, :items)) as s(tenant, project, roots, items);
insert into public.feature_node (id, org_id, project_id, kind, title, position)
select reads.id(s.project || 'node' || g), reads.id('org-' || s.tenant), reads.id(s.project), 'module', 'node ' || g, g - 1
  from spec as s, generate_series(1, s.roots) as g;
insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
select reads.id('child' || g), reads.id('org-t0'), reads.id('project-t0'), reads.id('project-t0node1'),
       'feature', 'child ' || g, g - 1
  from generate_series(1, :siblings) as g;
insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
select uuidv7(), reads.id('org-' || s.tenant), reads.id(s.project), reads.id(s.project || 'node' || (g % 200 + 1)),
       'item ' || g, (array['critical', 'high', 'medium', 'low'])[g % 4 + 1],
       case when g % 10 = 0 then 'draft' else 'active' end, 'manual', g / 200
  from spec as s, generate_series(1, s.items) as g;
analyze public.organization, public.project, public.feature_node, public.checklist_item;

select reads.id('org-t0') as org, reads.id('project-t0') as project, reads.id('project-wide') as wide,
       reads.id('project-t0node1') as parent, :siblings / 2 as middle, :items / 400 as item_middle,
       :wide_items / 400 as wide_middle,
       '00000000-0000-0000-0000-000000000000' as low,
       (select array_agg(id)::text from (select id from public.feature_node
          where project_id = reads.id('project-t0') and parent_id is null order by position limit 201) as p) as page_ids,
       (select id from public.feature_node
          where project_id = reads.id('project-t0') and parent_id is null and position = :siblings / 2) as middle_id,
       (select id from public.feature_node
          where parent_id = reads.id('project-t0node1') and position = :siblings / 2) as middle_child \gset

--@read roots first page 201 | execute s_03_tree_roots_first(:'org', :'project', 201)
--@read roots next page 201 | execute s_03_tree_roots_next(:'org', :'project', :middle, :'middle_id', 201)
--@read children first page 201 | execute s_03_tree_children_first(:'org', :'project', :'parent', 201)
--@read children next page 201 | execute s_03_tree_children_next(:'org', :'project', :'parent', :middle, :'middle_child', 201)
--@read counts for a 201 node page | execute s_03_tree_counts(:'org', :'project', :'page_ids')
--@read order tag read, 1000 roots | execute s_03_tree_siblings_root(:'org', :'project')
--@read order tag read, 1000 children | execute s_03_tree_siblings_child(:'org', :'project', :'parent')
--@read items unfiltered first page 51, 1500 items | execute s_03_items_list(:'org', :'project', null, null, null, null, null, 51)
--@read items unfiltered first page 201, 1500 items | execute s_03_items_list(:'org', :'project', null, null, null, null, null, 201)
--@read items unfiltered middle page 201, 1500 items | execute s_03_items_list(:'org', :'project', null, null, null, :item_middle, :'low', 201)
--@read items unfiltered first page 201, 10000 items | execute s_03_items_list(:'org', :'wide', null, null, null, null, null, 201)
--@read items unfiltered middle page 201, 10000 items | execute s_03_items_list(:'org', :'wide', null, null, null, :wide_middle, :'low', 201)
--@read items state filter 201, 10000 items | execute s_03_items_list(:'org', :'wide', null, 'draft', null, null, null, 201)
--@read items by node_id (indexed control) 201 | execute s_03_items_list(:'org', :'project', :'parent', null, null, null, null, 201)
