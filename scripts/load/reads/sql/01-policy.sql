-- Question: what do the policy revision write and read paths cost, and does unbounded growth hurt?
-- Source (stmt/01-*.sql): PolicyRevisionSql ReadByHashVisible/RevisionSlot/InsertRevision, PolicyRevisionReadSql.ById,
--   the list pages. 64 KiB = PolicyEndpoints.MaxPolicyBytes (PolicyEndpoints.cs:29); page 200 = MaxLimit (:39).
-- Size [INFERENCE]: 500 revisions of one project (more than one policy edit per working day for a year; O1 gives no
--   figure), 3 neighbour tenants of the same size; bodies about 1 KiB, and one at the 64 KiB cap.
-- Verdict [INFERENCE: no read budget exists]: close the growth question if every statement uses an index, warm median
--   <= 10 ms and max <= 100 ms at 500 revisions, and the table stays under 100 MB. Keep otherwise.
-- NOT measured here: the handler scanning the body twice and the unpooled buffer are CPU and memory in the .NET
--   process. The by-id read at the cap gives only the database share; do not close those from this file.
select reads.tenant(t) from unnest(array['t0', 'n1', 'n2', 'n3']) as t \g /dev/null
select greatest((500 * :scale)::int, 20) as revisions \gset
insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
select uuidv7(), reads.id('org-' || t), reads.id('project-' || t), g, reads.sha(t || '-' || g),
       jsonb_build_object('rules', (select string_agg(md5(t || g || '-' || i), '') from generate_series(1, 30) as i)),
       'draft', reads.id('member')
  from unnest(array['t0', 'n1', 'n2', 'n3']) as t, generate_series(1, :revisions) as g;
insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
select reads.id('rev-cap'), reads.id('org-t0'), reads.id('project-t0'), :revisions + 1, reads.sha('cap'),
       jsonb_build_object('rules', (select string_agg(md5('cap' || i), '') from generate_series(1, 2040) as i)),
       'draft', reads.id('member');
analyze public.organization, public.project, public.policy_revision;

select reads.id('org-t0') as org, reads.id('project-t0') as project, reads.id('member') as member,
       reads.id('rev-cap') as rev_cap, reads.sha('cap') as hash_cap, reads.sha('new') as hash_new,
       :revisions + 2 as next_no, :revisions / 2 as middle_no \gset
select id as rev_small, hash as hash_small, body::text as body_small
  from public.policy_revision where id <> :'rev_cap' and project_id = :'project' and revision_no = 1 \gset
select body::text as body_cap from public.policy_revision where id = :'rev_cap' \gset

select octet_length(body::text) as body_text_bytes, pg_column_size(body) as body_stored_bytes
  from public.policy_revision where id in (:'rev_small', :'rev_cap') order by 1;
select count(*) as rows, pg_total_relation_size('public.policy_revision') as total_bytes,
       pg_total_relation_size('public.policy_revision') / count(*) as bytes_per_row
  from public.policy_revision;

--@read by-id body 1KiB | execute s_01_policy_by_id(:'rev_small')
--@read by-id body 64KiB | execute s_01_policy_by_id(:'rev_cap')
--@read fast-path read by hash 1KiB | execute s_01_policy_read_by_hash(:'org', :'project', :'hash_small')
--@read fast-path read by hash 64KiB | execute s_01_policy_read_by_hash(:'org', :'project', :'hash_cap')
--@read slot, new hash | execute s_01_policy_slot(:'org', :'project', :'hash_new')
--@read slot, existing 64KiB hash | execute s_01_policy_slot(:'org', :'project', :'hash_cap')
--@read list first page 201 | execute s_01_policy_first_page(:'org', :'project', 201)
--@read list next page 201 from the middle | execute s_01_policy_next_page(:'org', :'project', :middle_no, :'rev_small', 201)
--@write insert revision 1KiB | execute s_01_policy_insert(uuidv7(), :'org', :'project', :next_no, :'hash_new', :'body_small', 'draft', :'member')
--@write insert revision 64KiB | execute s_01_policy_insert(uuidv7(), :'org', :'project', :next_no, :'hash_new', :'body_cap', 'draft', :'member')
