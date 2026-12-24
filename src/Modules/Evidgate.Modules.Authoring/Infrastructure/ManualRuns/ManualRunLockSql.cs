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
}

/// <summary>What <see cref="ManualRunLockSql.LockRun"/> reads.</summary>
internal sealed class ManualRunLockRow
{
    public Guid ProjectId { get; init; }

    public string State { get; init; } = string.Empty;

    public Guid? ReleaseId { get; init; }
}
