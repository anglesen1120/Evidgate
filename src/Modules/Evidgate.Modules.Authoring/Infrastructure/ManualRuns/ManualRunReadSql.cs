namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>
/// The read SQL of the manual runs: a project list keyset by (created_at, id) descending, the run header alone, and
/// a keyset page of the pinned cases with the pinned text and each case's latest result. Every count and the latest
/// result are set-based reads inside the one statement of the route, so the statement count never grows with the
/// page or the run's size.
/// </summary>
internal static class ManualRunReadSql
{
    /// <summary>One page of a project's runs, newest first, with each run's pinned case count.</summary>
    internal const string List = """
        select r.id, r.name, r.build_label, r.state, r.environment_revision_id, r.release_id, r.created_at, r.closed_at,
               (select count(*)::int
                  from public.manual_run_case c
                 where c.org_id = r.org_id and c.project_id = r.project_id and c.manual_run_id = r.id) as case_count
          from public.manual_run r
         where r.org_id = @org_id and r.project_id = @project_id
           and (@after_created_at::timestamptz is null
                or (r.created_at, r.id) < (@after_created_at::timestamptz, @after_id::uuid))
         order by r.created_at desc, r.id desc
         limit @limit
        """;

    /// <summary>One run's header with its pinned case count and, when closed, its frozen revision's id and hash.</summary>
    internal const string GetHeader = """
        select r.id, r.project_id, r.name, r.build_label, r.state, r.environment_revision_id, r.release_id, r.created_at,
               r.closed_at, v.id as manual_evidence_revision_id, v.content_hash,
               (select count(*)::int
                  from public.manual_run_case c
                 where c.org_id = r.org_id and c.project_id = r.project_id and c.manual_run_id = r.id) as case_count
          from public.manual_run r
          left join public.manual_evidence_revision v
            on v.org_id = r.org_id and v.project_id = r.project_id and v.manual_run_id = r.id
         where r.org_id = @org_id and r.id = @id
        """;

    /// <summary>
    /// One page of a run's pinned cases in position order: the pinned authoring version's number and stored content,
    /// and the case's latest result (the highest seq) or nulls when nothing was recorded.
    /// </summary>
    internal const string Cases = """
        select c.id as run_case_id, c.manual_test_case_id, c.authoring_version_id, c.position,
               v.version_no, v.content::text as content,
               res.id as latest_result_id, res.status as latest_result_status, res.note as latest_result_note,
               res.executed_by as latest_result_executed_by, res.executed_at as latest_result_executed_at,
               res.seq as latest_result_seq
          from public.manual_run_case c
          join public.authoring_version v
            on v.org_id = c.org_id and v.project_id = c.project_id and v.id = c.authoring_version_id
          left join lateral (
            select m.id, m.status, m.note, m.executed_by, m.executed_at, m.seq
              from public.manual_result m
             where m.org_id = c.org_id and m.project_id = c.project_id and m.manual_run_case_id = c.id
             order by m.seq desc
             limit 1
          ) res on true
         where c.org_id = @org_id and c.project_id = @project_id and c.manual_run_id = @manual_run_id
           and (@after_position::integer is null or c.position > @after_position::integer)
         order by c.position
         limit @limit
        """;
}

/// <summary>One row of a run list with its pinned case count.</summary>
internal sealed class ManualRunListRow
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string BuildLabel { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public Guid? EnvironmentRevisionId { get; set; }

    public Guid? ReleaseId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public int CaseCount { get; set; }
}

/// <summary>One run's header with its pinned case count.</summary>
internal sealed class ManualRunHeaderRow
{
    public Guid Id { get; set; }

    public Guid ProjectId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string BuildLabel { get; set; } = string.Empty;

    public string State { get; set; } = string.Empty;

    public Guid? EnvironmentRevisionId { get; set; }

    public Guid? ReleaseId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ClosedAt { get; set; }

    public Guid? ManualEvidenceRevisionId { get; set; }

    public string? ContentHash { get; set; }

    public int CaseCount { get; set; }
}

/// <summary>One pinned case of a run with its pinned version and latest result columns.</summary>
internal sealed class ManualRunCaseRow
{
    public Guid RunCaseId { get; set; }

    public Guid ManualTestCaseId { get; set; }

    public Guid AuthoringVersionId { get; set; }

    public int Position { get; set; }

    public int VersionNo { get; set; }

    public string Content { get; set; } = "{}";

    public Guid? LatestResultId { get; set; }

    public string? LatestResultStatus { get; set; }

    public string? LatestResultNote { get; set; }

    public Guid? LatestResultExecutedBy { get; set; }

    public DateTime? LatestResultExecutedAt { get; set; }

    public int? LatestResultSeq { get; set; }
}
