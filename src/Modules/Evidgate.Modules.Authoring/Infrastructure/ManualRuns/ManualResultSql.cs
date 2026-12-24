namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>The statements that append a result and bind a release; both run after <see cref="ManualRunLockSql.LockRun"/>.</summary>
internal static class ManualResultSql
{
    /// <summary>
    /// Appends one result to a case of this run. The case predicate returns no row for a case of another run, project or
    /// tenant, so the caller answers one not-found. The sequence is read under the run lock, so two appends to one case
    /// can never take the same number.
    /// </summary>
    internal const string Append = """
        insert into public.manual_result
            (id, org_id, project_id, manual_run_id, manual_run_case_id, seq, status, note, executed_by)
        select @id, c.org_id, c.project_id, c.manual_run_id, c.id,
               coalesce((select max(m.seq)
                           from public.manual_result m
                          where m.org_id = c.org_id and m.manual_run_case_id = c.id), 0) + 1,
               @status, @note, @executed_by
          from public.manual_run_case c
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.manual_run_id = @run_id
           and c.id = @run_case_id
        returning seq, executed_at
        """;

    /// <summary>
    /// Links the files to the appended result. Only a ready file of this run case is selected, so a file that changed
    /// state since it was read is skipped rather than linked; a file already named by another result is skipped too.
    /// The caller compares the count with the ids it sent.
    /// </summary>
    internal const string InsertArtifacts = """
        insert into public.manual_result_artifact
            (id, org_id, project_id, manual_run_id, manual_run_case_id, result_id, artifact_id, sha256)
        select u.id, @org_id, @project_id, @run_id, @run_case_id, @result_id, a.id, a.checksum
          from unnest(@ids::uuid[], @artifact_ids::uuid[]) as u(id, artifact_id)
          join public.artifact a
            on a.org_id = @org_id and a.id = u.artifact_id
         where a.project_id = @project_id
           and a.manual_run_id = @run_id
           and a.manual_run_case_id = @run_case_id
           and a.state = 'ready'
        on conflict (org_id, artifact_id) do nothing
        """;

    /// <summary>The file links of the results on one page of a run, ordered by artifact id within each result.</summary>
    internal const string ReadArtifacts = """
        select l.result_id, l.artifact_id
          from public.manual_result_artifact l
         where l.org_id = @org_id and l.result_id = any(@result_ids::uuid[])
         order by l.artifact_id
        """;

    /// <summary>Points an open run at a release; the one column the application role may change.</summary>
    internal const string BindRelease = """
        update public.manual_run
           set release_id = @release_id
         where org_id = @org_id and id = @run_id
        """;
}

/// <summary>What <see cref="ManualResultSql.Append"/> returns.</summary>
internal sealed class ManualResultAppendRow
{
    public int Seq { get; init; }

    public DateTime ExecutedAt { get; init; }
}

/// <summary>One row of <see cref="ManualResultSql.ReadArtifacts"/>.</summary>
internal sealed class ManualResultArtifactLinkRow
{
    public Guid ResultId { get; init; }

    public Guid ArtifactId { get; init; }
}
