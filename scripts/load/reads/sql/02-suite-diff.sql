-- Row: suite diff loads unused member columns. docs/status-carried.md:176.
-- Source (stmt/02-suite-detail.sql): SuiteReadSql.RevisionDetail, run twice per GET /suite-revisions/{id}/diff.
--   The row cites SuiteReadSql.cs:112-114, which is stale: those lines are now another statement.
--   s_02_suite_detail_slim is the same text without 'params' and 'ordinal' in the member object: measurement only.
-- Size: 1,500 members = top of the pilot suite size (docs/decisions/O1-pilot-profile.md: 200-1,500 tests), edges on
--   10 % of them [INFERENCE], params about 90 B [INFERENCE]; sensitivity: params near the 8 KiB column cap, and the
--   caps of 10,000 members / about 50,000 edges. 3 neighbour tenants with a pilot suite each.
-- Verdict [INFERENCE]: close (keep the columns) if at 1,500 members with small params full minus slim is <= 5 ms
--   median per call, or <= 10 %. Keep the row (drop the columns in a later change) if it is larger.
begin;
select reads.tenant(t) from unnest(array['t0', 'n1', 'n2', 'n3']) as t \g /dev/null
create temp table spec on commit drop as
select s.tenant, s.tag, greatest((s.members * :scale)::int, 20) as members, s.edges_back, s.every, s.params_bytes
  from (values ('t0', 'pilot', 1500, 1, 10, 0), ('t0', 'heavy', 1500, 1, 10, 8000), ('t0', 'cap', 10000, 5, 1, 0),
               ('n1', 'pilot', 1500, 1, 10, 0), ('n2', 'pilot', 1500, 1, 10, 0), ('n3', 'pilot', 1500, 1, 10, 0))
       as s(tenant, tag, members, edges_back, every, params_bytes);

insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
select reads.id('case-' || t.tenant || g), reads.id('org-' || t.tenant), reads.id('project-' || t.tenant),
       uuidv7(), 'case ' || g, 'playwright', 'abcdef0'
  from (select tenant, max(members) as members from spec group by tenant) as t, generate_series(1, t.members) as g;
insert into public.test_revision (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash)
select reads.id('caserev-' || t.tenant || g), reads.id('org-' || t.tenant), reads.id('case-' || t.tenant || g),
       reads.sha(t.tenant || g), 'abcdef0', 'tests/case-' || g || '.spec.ts', 'playwright',
       reads.sha(t.tenant || g), reads.sha(t.tenant || g)
  from (select tenant, max(members) as members from spec group by tenant) as t, generate_series(1, t.members) as g;
insert into public.variant (id, org_id, project_id, variant_hash, params)
select reads.id('variant-' || tenant || params_bytes), reads.id('org-' || tenant), reads.id('project-' || tenant),
       reads.sha('variant-' || params_bytes),
       case when params_bytes = 0
            then '{"browser":"chromium","viewport":"1280x720","locale":"vi-VN","shard":"1"}'::jsonb
            else jsonb_build_object('blob', (select left(string_agg(md5(i::text), ''), v.params_bytes)
                                             from generate_series(1, v.params_bytes / 32 + 1) as i)) end
  from (select distinct tenant, params_bytes from spec) as v;

insert into public.suite (id, org_id, project_id, name, slug)
select reads.id('suite-' || tenant || tag), reads.id('org-' || tenant), reads.id('project-' || tenant), tag, tag
  from spec;
insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
select reads.id('suiterev-' || tenant || tag), reads.id('org-' || tenant), reads.id('suite-' || tenant || tag), 1,
       reads.sha('suiterev-' || tenant || tag), '{"kind":"none"}', '{"max_retries":1}'
  from spec;
insert into public.suite_member (id, org_id, suite_revision_id, case_revision_id, variant_id, ordinal)
select reads.id('member-' || s.tenant || s.tag || g), reads.id('org-' || s.tenant),
       reads.id('suiterev-' || s.tenant || s.tag), reads.id('caserev-' || s.tenant || g),
       reads.id('variant-' || s.tenant || s.params_bytes), g - 1
  from spec as s, generate_series(1, s.members) as g;
insert into public.case_dependency (id, org_id, suite_revision_id, parent_member_id, child_member_id)
select uuidv7(), reads.id('org-' || s.tenant), reads.id('suiterev-' || s.tenant || s.tag),
       reads.id('member-' || s.tenant || s.tag || (g - k)), reads.id('member-' || s.tenant || s.tag || g)
  from spec as s, generate_series(1, s.members) as g, generate_series(1, s.edges_back) as k
 where g > k and g % s.every = 0;
commit;
analyze public.organization, public.project, public.test_case, public.test_revision, public.variant, public.suite,
        public.suite_revision, public.suite_member, public.case_dependency;

select reads.id('org-t0') as org, reads.id('suiterev-t0pilot') as pilot, reads.id('suiterev-t0heavy') as heavy,
       reads.id('suiterev-t0cap') as cap \gset

-- Bytes the application receives and deserialises for one call.
create temp table payload (label text, members_bytes int, edges_bytes int);
create temp table one as execute s_02_suite_detail(:'pilot');
insert into payload select 'pilot full', octet_length(members_json), octet_length(edges_json) from one;
drop table one;
create temp table one as execute s_02_suite_detail_slim(:'pilot');
insert into payload select 'pilot slim', octet_length(members_json), octet_length(edges_json) from one;
drop table one;
create temp table one as execute s_02_suite_detail(:'cap');
insert into payload select 'cap full', octet_length(members_json), octet_length(edges_json) from one;
drop table one;
create temp table one as execute s_02_suite_detail_slim(:'cap');
insert into payload select 'cap slim', octet_length(members_json), octet_length(edges_json) from one;
drop table one;
table payload;

--@read pilot 1500 members full | execute s_02_suite_detail(:'pilot')
--@read pilot 1500 members slim | execute s_02_suite_detail_slim(:'pilot')
--@read 1500 members 8KiB params full | execute s_02_suite_detail(:'heavy')
--@read 1500 members 8KiB params slim | execute s_02_suite_detail_slim(:'heavy')
--@read cap 10000 members full | execute s_02_suite_detail(:'cap')
--@read cap 10000 members slim | execute s_02_suite_detail_slim(:'cap')
