namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// The statements of the stuck-run sweep: the platform scan that names the runs due a repair and its action, the
/// per-run lock that serialises two sweeps on the same run, and the marker insert that makes each action happen once.
/// </summary>
/// <remarks>
/// <para>
/// The scan calls <c>evidgate.stuck_runs</c> on the <c>evidgate_worker_sched</c> connection: the owner
/// <c>SECURITY DEFINER</c> projection that reads <c>public.run</c>, its state events and its repair markers across
/// tenants and returns only <c>(org_id, run_id, action)</c>. The role holds <c>EXECUTE</c> on that function and no
/// privilege on the tables, so the boundary is a grant. "Due" is decided by the database (<c>now()</c> inside the
/// function), so application time can neither widen nor narrow the interval the schedule fixed.
/// </para>
/// <para>
/// The lock and the insert run inside the run's own tenant scope and name <c>org_id</c> explicitly. The marker's
/// unique key <c>(org_id, run_id, action)</c> is the guard: <c>on conflict do nothing</c> carries no target, so two
/// sweeps that both saw the same candidate cannot both record the action, and the second one gets zero rows.
/// </para>
/// </remarks>
internal static class StuckRunSql
{
    /// <summary>
    /// The runs due a repair, with the action each is due, ordered by deadline so the oldest stuck runs are served
    /// first; the function clamps the limit, so a caller can only narrow the batch.
    /// </summary>
    internal const string ReadCandidates = """
        select org_id, run_id, action
          from evidgate.stuck_runs(@interval, @limit)
        """;

    /// <summary>
    /// The run row, locked <c>FOR NO KEY UPDATE OF r</c> and taken before the marker insert: the module's lock order
    /// is run → slot, and the lock is what makes the terminal check and the insert one decision — a run cancelled
    /// while the sweep waited here reads terminal and is left alone. The lock mode matches every other run writer,
    /// so a locking sweep cannot deadlock an upgrade that a <c>FOR SHARE</c> would.
    /// </summary>
    internal const string LockRun = """
        select r.state as "State",
               r.project_id as "ProjectId"
          from public.run r
         where r.org_id = @org_id and r.id = @run_id
           for no key update of r
        """;

    /// <summary>
    /// Records the repair marker once. No conflict target: any unique key of the table guards the insert (today the
    /// <c>(org_id, run_id, action)</c> key), and the row count tells the sweep whether this call won the action. A
    /// state event committed while the sweep waited for the run lock also yields no row: this separate statement sees
    /// it, the locking read's own snapshot would not.
    /// </summary>
    internal const string InsertRepair = """
        insert into public.run_repair (id, org_id, run_id, action)
        select @id, @org_id, @run_id, @action
         where not exists (select 1 from public.run_state_event e
                            where e.org_id = @org_id and e.run_id = @run_id and e.occurred_at >= now() - @interval)
        on conflict do nothing
        """;
}

/// <summary>One run the scan named, with the repair action it is due.</summary>
/// <param name="OrgId">The run's tenant; the scope of the repair write.</param>
/// <param name="RunId">The stuck run.</param>
/// <param name="Action">The action the scan says is due: <c>reconcile_retry</c> or <c>stuck_alert</c>.</param>
internal sealed record StuckRunCandidate(Guid OrgId, Guid RunId, string Action);

/// <summary>One run row as the sweep locks it: the state it decides on and the project its audit row names.</summary>
/// <param name="State">The run's state under the lock.</param>
/// <param name="ProjectId">The project of the run.</param>
internal sealed record StuckRunRow(string State, Guid ProjectId);
