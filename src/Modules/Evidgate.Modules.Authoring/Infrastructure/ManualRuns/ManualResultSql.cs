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
