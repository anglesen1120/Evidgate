-- Size snapshot of every public table and index, plus the two denominators of the row-size
-- report. row-size.sh takes it before and after a burst and reports the difference per event
-- and per result. Sizes are pg_total_relation_size (table, TOAST and indexes) and
-- pg_relation_size per index: allocated pages, so dead tuples and fill factor are in them.
copy (
  select 'table' as kind, c.relname::text as name, pg_total_relation_size(c.oid) as total_bytes,
         pg_table_size(c.oid) as table_bytes, pg_indexes_size(c.oid) as index_bytes,
         coalesce(t.n_tup_ins, 0) as rows_inserted
    from pg_class c
    join pg_namespace n on n.oid = c.relnamespace and n.nspname = 'public'
    left join pg_stat_user_tables t on t.relid = c.oid
   where c.relkind in ('r', 'p')
  union all
  select 'index', i.indexrelname || ' on ' || i.relname, pg_relation_size(i.indexrelid), 0, 0, 0
    from pg_stat_user_indexes i where i.schemaname = 'public'
  union all
  select 'count', 'event', count(*), 0, 0, 0 from public.event
  union all
  select 'count', 'case_attempt', count(*), 0, 0, 0 from public.case_attempt
  order by 1, 3 desc
) to stdout with csv header;
