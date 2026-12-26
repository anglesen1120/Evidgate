-- Question: is the default connection pool large enough for the authoring code allocator?
-- Source (stmt/04-*.sql): AuthoringCodeAllocator.cs (tenant setting :48, batch :401-408, reserve :417-425) and
--   AuthoringSql.cs (counter and prefix statements). The pool itself is NOT a statement: no Maximum Pool Size is
--   configured, so Npgsql's default of 100 per data source applies, and a create holds two connections.
-- What this measures: each statement, then the allocator's whole own transaction (with commit) run by 1, 8 and 32
--   clients against ONE project's counter row. Compare max_connections (printed above) with the pool default.
-- What it cannot measure: pool acquire waits, the 5 s acquire timeout and the request's first connection; those need
--   the running application under concurrent creates.
-- Size [INFERENCE]: one pilot team; 32 concurrent creates on one project is far above one QA team.
-- Verdict [INFERENCE]: close the sizing question for the pilot if at 32 clients p95 <= 500 ms, max < 5 s and no
--   transaction fails (peak demand is then 2 x concurrent creates, inside 100). Keep it otherwise.
select reads.tenant('t0') \g /dev/null
insert into public.authoring_code_counter (id, org_id, project_id)
values (reads.id('counter'), reads.id('org-t0'), reads.id('project-t0'));
analyze public.organization, public.project, public.authoring_code_counter;

select reads.id('org-t0') as org, reads.id('project-t0') as project \gset

--@read tenant setting | execute s_04_alloc_set_tenant(:'org')
--@read case prefix | execute s_04_alloc_prefix(:'org', :'project')
--@read lock timeout setting | execute s_04_alloc_lock_timeout
--@write ensure counter (row exists) | execute s_04_alloc_ensure(uuidv7(), :'org', :'project')
--@write allocate one code | execute s_04_alloc_allocate(:'org', :'project')
--@write allocate a block of 100 | execute s_04_alloc_batch(uuidv7(), :'org', :'project', 100)
--@write reserve at least 1000 | execute s_04_alloc_reserve(uuidv7(), :'org', :'project', 1000)
