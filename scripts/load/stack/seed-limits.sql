-- Results-quota counters of one synthetic tenant, written as the superuser (the app role
-- cannot lower a limit or raise `used` past it by design, and a counter row is how a plan-less
-- organisation carries a limit at all). A scope with no row has no limit, so a burst tenant
-- gets rows with a limit far above the burst: the gate then runs its real row-lock path
-- (org counter, then project counter) instead of being skipped.
-- variables: org, project, used, quota_limit, scopes ('both' | 'org')
select to_char(now() at time zone 'UTC', 'YYYY-MM') as period \gset
insert into public.quota_counter (id, org_id, project_id, period, metric, used, quota_limit)
select gen_random_uuid(), :'org'::uuid, s.project_id, :'period', 'results', :used, :quota_limit
  from (values (null::uuid), (:'project'::uuid)) as s(project_id)
 where :'scopes' = 'both' or s.project_id is null
on conflict do nothing;
