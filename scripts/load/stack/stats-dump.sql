-- Sections of the per-run statistics dump. stats.sh runs each `-- @@ <name>` section on its
-- own and writes it to <name>.csv. The harness's own statements (the sampler, this dump) are
-- left out. pg_stat_statements timing covers the whole statement including lock waits, so an
-- advisory-lock statement's mean and max ARE the time spent waiting for that lock.
-- Statement classes are matched on the normalised text, where constants appear as $n.

-- @@ statements
copy (
  select s.queryid, s.calls, round(s.total_exec_time::numeric, 2) as total_ms,
         round(s.mean_exec_time::numeric, 3) as mean_ms, round(s.max_exec_time::numeric, 2) as max_ms,
         round(s.stddev_exec_time::numeric, 3) as stddev_ms, s.rows,
         s.shared_blks_hit, s.shared_blks_read, s.shared_blks_dirtied, s.shared_blks_written,
         s.wal_records, s.wal_bytes, s.temp_blks_written, r.rolname as role,
         regexp_replace(left(s.query, 400), '\s+', ' ', 'g') as query
    from pgss.pg_stat_statements s
    join pg_roles r on r.oid = s.userid
   where s.dbid = (select oid from pg_database where datname = 'evidgate')
     and s.query not like '%json_build_object(%' and s.query not like '%pgss.pg_stat_statements%'
     and s.query not like '%--tick-end--%'
   order by s.total_exec_time desc
) to stdout with csv header;

-- @@ classes
copy (
  with c as (
    select case
             when s.query ~* 'insert\s+into\s+public\.event(\s|$)' then 'event_batch_insert'
             when s.query ~* 'insert\s+into\s+public\.event_batch' then 'event_batch_receipt_insert'
             when s.query ~* 'insert\s+into\s+public\.case_attempt' then 'case_attempt_write'
             when s.query ~* 'pg_advisory_xact_lock\s*\(\s*hashtext' then 'audit_advisory_lock'
             when s.query ~* 'pg_advisory_xact_lock_shared' then 'usage_plan_advisory_lock_shared'
             when s.query ~* 'pg_try_advisory_xact_lock' then 'schedule_try_advisory_lock'
             when s.query ~* 'pg_advisory_xact_lock' then 'queue_advisory_lock'
             when s.query ~* 'quota_counter' then 'quota_gate'
             when s.query ~* 'public\.task' then 'task_queue'
             when s.query ~* 'public\.outbox' then 'outbox'
             else 'other'
           end as class, s.*
      from pgss.pg_stat_statements s
     where s.dbid = (select oid from pg_database where datname = 'evidgate')
       and s.query not like '%json_build_object(%' and s.query not like '%pgss.pg_stat_statements%'
  )
  select class, count(*) as statements, sum(calls) as calls,
         round((sum(total_exec_time) / nullif(sum(calls), 0))::numeric, 3) as mean_ms,
         round(max(max_exec_time)::numeric, 2) as max_ms,
         round(sum(total_exec_time)::numeric, 2) as total_ms, sum(rows) as rows
    from c group by class order by sum(total_exec_time) desc
) to stdout with csv header;

-- @@ audit_per_org
-- Audit rows per organisation and action: each audited command takes that organisation's
-- audit lock once, so the row rate per org is the lock's arrival rate (pg_stat_statements has
-- no organisation dimension). Pair it with the fixture's producers count per tenant.
copy (
  select org_id, action, count(*) as audit_rows, min(created_at) as first_at, max(created_at) as last_at,
         round(count(*) / greatest(extract(epoch from max(created_at) - min(created_at)), 1)::numeric, 2) as rows_per_second
    from public.audit_log group by org_id, action order by org_id, action
) to stdout with csv header;

-- @@ database
copy (
  select xact_commit, xact_rollback, blks_read, blks_hit, tup_inserted, tup_updated, tup_deleted,
         conflicts, temp_files, temp_bytes, deadlocks, round(blk_read_time::numeric, 1) as blk_read_ms,
         round(blk_write_time::numeric, 1) as blk_write_ms
    from pg_stat_database where datname = 'evidgate'
) to stdout with csv header;

-- @@ wal
copy (select wal_records, wal_fpi, wal_bytes, wal_buffers_full from pg_stat_wal) to stdout with csv header;

-- @@ checkpointer
copy (
  select num_timed, num_requested, round(write_time::numeric, 1) as write_ms, round(sync_time::numeric, 1) as sync_ms,
         buffers_written from pg_stat_checkpointer
) to stdout with csv header;

-- @@ io
-- Times stay 0 unless track_io_timing is on; the dev default leaves it off.
copy (
  select backend_type, object, context, reads, writes, fsyncs, round(read_time::numeric, 1) as read_ms,
         round(write_time::numeric, 1) as write_ms, round(fsync_time::numeric, 1) as fsync_ms
    from pg_stat_io where coalesce(reads, 0) + coalesce(writes, 0) + coalesce(fsyncs, 0) > 0
   order by backend_type, object, context
) to stdout with csv header;
