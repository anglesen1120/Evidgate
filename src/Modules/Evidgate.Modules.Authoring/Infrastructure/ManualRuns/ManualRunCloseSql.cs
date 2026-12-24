namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>The statements of a close; each runs after <see cref="ManualRunLockSql.LockRun"/>, so the run cannot change under it.</summary>
internal static class ManualRunCloseSql
{
    /// <summary>
    /// Every pinned case of the run with its latest result, in one read whatever the case count. The time is rendered
    /// by the database at microsecond precision, so the frozen text is the stored instant exactly.
    /// </summary>
    internal const string ReadSnapshot = """
        select c.manual_test_case_id, c.authoring_version_id, c.id as run_case_id,
               l.id as result_id, l.status,
               to_char(l.executed_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') as executed_at,
               coalesce((select json_agg(json_build_object('artifact_id', f.artifact_id, 'sha256', f.sha256)
                                             order by f.artifact_id)
                           from public.manual_result_artifact f
                          where f.org_id = c.org_id and f.result_id = l.id), '[]'::json)::text as files
          from public.manual_run_case c
          left join lateral (
                 select m.id, m.status, m.executed_at
                   from public.manual_result m
                  where m.org_id = c.org_id and m.manual_run_case_id = c.id
                  order by m.seq desc
                  limit 1) l on true
         where c.org_id = @org_id and c.project_id = @project_id and c.manual_run_id = @run_id
        """;

    /// <summary>Writes the revision; the database stamps <c>closed_at</c>, which the state update copies.</summary>
    internal const string InsertRevision = """
        insert into public.manual_evidence_revision
            (id, org_id, project_id, manual_run_id, release_id, release_components_hash, results, content_hash,
             canonical_version)
        values (@id, @org_id, @project_id, @run_id, @release_id, @release_components_hash, @results::jsonb, @content_hash,
                @canonical_version)
        returning closed_at
        """;

    /// <summary>The one transition: open to closed, at the revision's own instant.</summary>
    internal const string CloseRun = """
        update public.manual_run
           set state = 'closed', closed_at = @closed_at, release_components_hash = @release_components_hash
         where org_id = @org_id and id = @run_id
        """;

    /// <summary>The revision of a run that is already closed, with its counts derived from the stored results.</summary>
    internal const string ReadReceipt = """
        select v.id, v.release_id, v.content_hash,
               jsonb_array_length(v.results) as case_count,
               (select count(*)::int
                  from jsonb_array_elements(v.results) e
                 where e ->> 'result_id' is null) as without_result_count
          from public.manual_evidence_revision v
         where v.org_id = @org_id and v.manual_run_id = @run_id
        """;
}

/// <summary>One row of <see cref="ManualRunCloseSql.ReadSnapshot"/>.</summary>
internal sealed class ManualSnapshotSqlRow
{
    public Guid ManualTestCaseId { get; init; }

    public Guid AuthoringVersionId { get; init; }

    public Guid RunCaseId { get; init; }

    public Guid? ResultId { get; init; }

    public string? Status { get; init; }

    public string? ExecutedAt { get; init; }

    public string Files { get; init; } = "[]";
}

/// <summary>What <see cref="ManualRunCloseSql.InsertRevision"/> returns.</summary>
internal sealed class ManualRevisionInsertRow
{
    public DateTime ClosedAt { get; init; }
}

/// <summary>What <see cref="ManualRunCloseSql.ReadReceipt"/> returns.</summary>
internal sealed class ManualRevisionReceiptRow
{
    public Guid Id { get; init; }

    public Guid? ReleaseId { get; init; }

    public string ContentHash { get; init; } = string.Empty;

    public int CaseCount { get; init; }

    public int WithoutResultCount { get; init; }
}
