namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>
/// The statements of the retention job and the orphan sweeper. All run in the tenant's own scope as the application
/// role and name <c>org_id</c> on every table; only the two <c>evidgate.</c> functions run as the sweep role.
/// </summary>
internal static class ArtifactSweepSql
{
    /// <summary>
    /// The rows retention may expire: a ready artifact past its own deadline, or past the project's current window,
    /// that no parse, scan, reprocess or intake still has to read. A run-bound artifact waits for its run to settle;
    /// an input artifact (no run) has no run to wait for and is due by age alone. A missing run never counts as
    /// settled: the run join is a left join and only a run-less row skips the state test. An artifact whose intake a
    /// stored generation names is never due, whatever its sort. 24-hour days, so no time zone moves the deadline.
    /// </summary>
    private const string Due = """
        from public.artifact a
          left join public.run r on r.org_id = a.org_id and r.id = a.run_id
          left join public.retention_policy p on p.org_id = a.org_id and p.project_id = a.project_id
         where a.org_id = @org_id
           and a.state = 'ready'
           and (a.run_id is null or r.state in ('complete', 'incomplete', 'canceled'))
           and coalesce(a.expires_at,
                 a.created_at + make_interval(hours => 24 * coalesce(p.artifact_days, @default_days))) <= @now
           and not exists (select 1 from public.task_in_scope t
                            where t.org_id = @org_id and t.artifact_id = a.id::text and t.state <> 'done')
           and not exists (select 1 from public.outbox_in_scope o
                            where o.org_id = @org_id and o.artifact_id = a.id::text and o.dispatched_at is null)
           and not exists (select 1 from public.raw_report_reprocess q
                            where q.org_id = @org_id and q.artifact_id = a.id
                              and q.created_at > @reprocess_since
                              and not exists (select 1 from public.raw_report d
                                               where d.org_id = @org_id and d.artifact_id = a.id
                                                 and d.parser_id = q.parser_id and d.parser_version = q.parser_version))
           and not exists (select 1 from public.authoring_intake i
                            where i.org_id = @org_id and i.artifact_id = a.id and i.state in ('received', 'extracting'))
           and not exists (select 1 from public.authoring_intake u
                           where u.org_id = @org_id and u.project_id = a.project_id and u.artifact_id = a.id
                             and exists (select 1 from public.authoring_generation g
                                          where g.org_id = @org_id and g.project_id = a.project_id
                                            and g.intake_ids @> jsonb_build_array(u.id)))
        """;

    internal const string MarkDue = """
        update public.artifact
           set state = 'pending_delete'
         where org_id = @org_id
           and state = 'ready'
           and id in (select a.id
        """ + "\n" + Due + "\n" + """
                       order by a.id
                       limit @limit
                         for update of a skip locked)
        """;

    internal const string CountDue =
        "select count(*)::integer from (select 1\n" + Due + "\nlimit @limit) due";

    internal const string CountPendingDelete = """
        select count(*)::integer from (
          select 1 from public.artifact where org_id = @org_id and state = 'pending_delete' limit @limit) pending
        """;

    internal const string ReadPendingDelete = """
        select id, object_key
          from public.artifact
         where org_id = @org_id
           and state = 'pending_delete'
           and id > @after
           and (@marked_before::timestamptz is null or updated_at <= @marked_before::timestamptz)
         order by id
         limit @limit
        """;

    /// <summary>The state predicate makes one worker the winner: only the rows it returns are audited.</summary>
    internal const string MarkDeleted = """
        update public.artifact
           set state = 'deleted'
         where org_id = @org_id
           and state = 'pending_delete'
           and id = any(@ids)
        returning id, project_id, run_id
        """;

    /// <summary>A completion holding the row is skipped, and one that committed first is re-read and excluded.</summary>
    internal const string RejectStaleUploads = """
        update public.artifact
           set state = 'rejected', failure_code = 'upload_expired'
         where org_id = @org_id
           and state in ('pending_upload', 'uploaded')
           and id in (select id from public.artifact
                       where org_id = @org_id
                         and state in ('pending_upload', 'uploaded')
                         and created_at <= @created_before
                       order by created_at
                       limit @limit
                         for update skip locked)
        returning id, project_id, run_id
        """;

    internal const string CountStaleUploads = """
        select count(*)::integer from (
          select 1 from public.artifact
           where org_id = @org_id and state in ('pending_upload', 'uploaded') and created_at <= @created_before
           limit @limit) stale
        """;

    /// <summary>The keys the sweeper's canary asks the store for: the tenant's newest evidence.</summary>
    internal const string ReadNewestKeys = """
        select object_key
          from public.artifact
         where org_id = @org_id
           and state = 'ready'
         order by created_at desc
         limit @limit
        """;

    /// <summary>And its oldest: a new or half-copied bucket that takes uploads holds the newest only.</summary>
    internal const string ReadOldestKeys = """
        select object_key
          from public.artifact
         where org_id = @org_id
           and state = 'ready'
         order by created_at
         limit @limit
        """;

    internal const string ReadByIds = """
        select id, state, object_key, failure_code
          from public.artifact
         where org_id = @org_id
           and id = any(@ids)
        """;

    /// <summary>
    /// The ready rows whose keys lie in the range one listing page covers. "C" collation, because the listing orders
    /// keys by bytes.
    /// </summary>
    internal const string ReadReadyInRange = """
        select id, project_id, object_key, object_absent_at
          from public.artifact
         where org_id = @org_id
           and state = 'ready'
           and object_key collate "C" > @after
           and object_key collate "C" <= @through
         order by object_key collate "C"
         limit @limit
        """;

    internal const string ClearAbsent = """
        update public.artifact
           set object_absent_at = null
         where org_id = @org_id
           and object_absent_at is not null
           and id = any(@ids)
        """;

    internal const string MarkAbsent = """
        update public.artifact
           set object_absent_at = @now
         where org_id = @org_id
           and state = 'ready'
           and object_absent_at is null
           and id = any(@ids)
        """;

    /// <summary>Only a row first seen missing at least one sweep ago; the marker is re-checked under the row lock.</summary>
    internal const string RejectMissing = """
        update public.artifact
           set state = 'rejected', failure_code = 'object_missing'
         where org_id = @org_id
           and state = 'ready'
           and object_absent_at <= @first_seen_before
           and id = any(@ids)
        returning id, project_id, run_id
        """;
}
