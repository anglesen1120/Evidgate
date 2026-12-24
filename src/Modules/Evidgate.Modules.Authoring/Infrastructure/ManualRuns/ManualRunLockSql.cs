namespace Evidgate.Modules.Authoring.Infrastructure.ManualRuns;

/// <summary>
/// The one lock every write to a run takes before it reads the state: it serialises result appends, release binds and
/// the state transition, so the state a writer saw is the state it commits under.
/// </summary>
internal static class ManualRunLockSql
{
    internal const string LockRun = """
        select r.project_id, r.state, r.release_id
          from public.manual_run r
         where r.id = @run_id and r.org_id = @org_id
           for update
        """;

    /// <summary>
    /// The pinned case of this run and project, or null for an unknown one or one of another run, project or tenant.
    /// Runs after <see cref="LockRun"/>, so the run cannot close under the caller.
    /// </summary>
    internal const string FindRunCase = """
        select c.id
          from public.manual_run_case c
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.manual_run_id = @run_id
           and c.id = @run_case_id
        """;
}

/// <summary>What <see cref="ManualRunLockSql.LockRun"/> reads.</summary>
internal sealed class ManualRunLockRow
{
    public Guid ProjectId { get; init; }

    public string State { get; init; } = string.Empty;

    public Guid? ReleaseId { get; init; }
}
