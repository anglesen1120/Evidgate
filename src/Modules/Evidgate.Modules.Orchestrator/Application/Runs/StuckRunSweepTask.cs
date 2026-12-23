using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>Payload of the stuck-run sweep's own fire.</summary>
/// <param name="Limit">
/// Runs one fire reads; the handler clamps it to <see cref="StuckRunSweeps.BatchSize"/>, so a payload can only
/// narrow the batch and never widen it past what one fire is sized for.
/// </param>
internal sealed record StuckRunSweepPayload(int Limit);

/// <summary>
/// Names and fixed bounds of the stuck-run sweep: the detector that follows the collection-deadline retry.
/// <para>
/// The collection-deadline sweep queues a reconcile for a run past its deadline, but a run that no transition
/// moves — its attempt dead-lettered, its producers gone quiet, a stuck shard nothing settles — stays open with
/// nothing left to notice it. This sweep reads the runs the database names as stuck (no state change for a full
/// interval past the deadline) and repairs each at most twice: one reconcile retry, and then, once the run is
/// still unmoved an interval after that retry, one alert row an operator can read. Nobody is paged.
/// </para>
/// <para>
/// The repair markers in <c>run_repair</c> are the idempotency guard: the scan decides which action a due run gets,
/// and the marker's unique key makes the action happen once even when two Workers or two ticks race the same run.
/// </para>
/// </summary>
internal static class StuckRunSweeps
{
    /// <summary>The task type the handler serves, which is also the schedule name.</summary>
    public const string ScheduleName = "stuck_run_sweep";

    /// <summary>
    /// Every ten minutes, the cadence of the deadline sweep it follows: the scan is keyed on a full interval with no
    /// state change, so a faster fire would only read the same candidates again.
    /// </summary>
    public const string Cron = "*/10 * * * *";

    /// <summary>How long a run must sit with no transition past its deadline before the sweep acts on it.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(10);

    /// <summary>Runs one fire reads; the function clamps to the same bound, so a payload can only narrow it.</summary>
    public const int BatchSize = 200;

    /// <summary>The action a run past its deadline with no retry yet is due.</summary>
    public const string ReconcileRetryAction = "reconcile_retry";

    /// <summary>The action a run still unmoved an interval after its retry is due.</summary>
    public const string StuckAlertAction = "stuck_alert";

    /// <summary>The audit action the alert row carries.</summary>
    public const string DriftDetectedAction = "drift_detected";

    /// <summary>The closed reason the alert row names.</summary>
    public const string StuckRunReason = "stuck_run";

    /// <summary>The actor of the alert row: a background sweep has no caller.</summary>
    public static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <summary>The schedule definition: platform task on the maintenance queue, one row per fire.</summary>
    public static ScheduleDefinition Sweep { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: ScheduleName,
        payloadFactory: _ => """{"limit":200}""");

    /// <summary>
    /// The outbox key of the one reconcile retry: its own key, so it never collides with the deadline sweep's
    /// attempts and the outbox's dedupe lands on the retry itself.
    /// </summary>
    /// <param name="runId">The stuck run the retry names.</param>
    public static string RetryIdempotencyKey(Guid runId) =>
        string.Create(CultureInfo.InvariantCulture, $"orchestrator:run:{runId:D}:reconcile:stuck");
}

/// <summary>
/// Platform task: reads every tenant's stuck runs through the sweep role's definer function, then repairs each one
/// inside that run's own tenant scope, and only there — the marker, the outbox row and the audit row all take their
/// tenant from the scope, never from the scan.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="RequiresTenant"/> is <c>false</c> because the scan spans tenants: it cannot run inside any one of them.
/// Tenant scoping happens per run instead (<see cref="ITenantScopeFactory.BeginAsync"/>), one scope per candidate, so
/// the only writes of this handler run under that run's tenant: the <c>run_repair</c> marker, the outbox row the
/// retry enqueues, and the alert's audit row.
/// </para>
/// <para>
/// The retry carries the collection-deadline trigger's own payload (<see cref="RunReconcileContract.DeadlinePayloadJson"/>)
/// and task type: the reconciler accepts it for the same runs the deadline sweep queues — a <c>queued</c>,
/// <c>running</c> or <c>collecting</c> run past its deadline — and an attempt that decides the run takes it out of
/// the scan for good. A run that stays open is what the alert row then names.
/// </para>
/// <para>
/// How long a run has been stuck is decided by the database (<c>now()</c> inside <c>evidgate.stuck_runs</c>), never by
/// <see cref="TimeProvider"/>: the reconcile attempt it triggers decides on the same clock, and two different clocks
/// would let the sweep act on a run the attempt still considers due. The fake clock of a test drives the schedule
/// ticks, never this comparison.
/// </para>
/// </remarks>
internal sealed partial class StuckRunSweepTaskHandler(
    IWorkerSchedDataSource sweep,
    ITenantScopeFactory scopes,
    ITenantDb db,
    IOutboxWriter outbox,
    IAuditTrail audit,
    ILogger<StuckRunSweepTaskHandler> logger) : ITaskHandler<StuckRunSweepPayload>
{
    /// <inheritdoc />
    public string TaskType => StuckRunSweeps.ScheduleName;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        StuckRunSweepPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var limit = Math.Clamp(payload.Limit, 1, StuckRunSweeps.BatchSize);
        var candidates = await ReadCandidatesAsync(limit, cancellationToken).ConfigureAwait(false);
        var retried = 0;
        var alerted = 0;
        var failed = 0;

        foreach (var candidate in candidates)
        {
            try
            {
                var action = await RepairAsync(candidate, cancellationToken).ConfigureAwait(false);
                if (string.Equals(action, StuckRunSweeps.ReconcileRetryAction, StringComparison.Ordinal))
                {
                    retried++;
                }
                else if (string.Equals(action, StuckRunSweeps.StuckAlertAction, StringComparison.Ordinal))
                {
                    alerted++;
                    LogAlerted(candidate.OrgId, candidate.RunId);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // The oldest run is offered first: letting it abort the tick would starve every other tenant.
                failed++;
                LogRepairFailed(candidate.OrgId, candidate.RunId, exception.GetType().Name);
            }
        }

        LogSwept(retried, alerted, failed, candidates.Count, limit);
    }

    /// <summary>One fire's candidates, read as the sweep role; the function clamps the limit and orders by deadline.</summary>
    private async Task<List<StuckRunCandidate>> ReadCandidatesAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(StuckRunSql.ReadCandidates, connection);
        command.Parameters.AddWithValue("interval", StuckRunSweeps.Interval);
        command.Parameters.AddWithValue("limit", limit);

        var rows = new List<StuckRunCandidate>(limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new StuckRunCandidate(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>
    /// Repairs one candidate in its own tenant scope and returns the action it performed, or null when it performed
    /// none. The run row is locked first, so a run that went terminal while the sweep waited is left alone, and the
    /// marker insert is what picks the one winner when two sweeps race the same run.
    /// </summary>
    private async Task<string?> RepairAsync(StuckRunCandidate candidate, CancellationToken cancellationToken)
    {
        if (!IsKnownAction(candidate.Action))
        {
            return null;
        }

        await using var orgScope = await scopes
            .BeginAsync(candidate.OrgId, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);

        var run = await db
            .QuerySingleOrDefaultAsync<StuckRunRow>(
                StuckRunSql.LockRun,
                new { org_id = candidate.OrgId, run_id = candidate.RunId },
                cancellationToken)
            .ConfigureAwait(false);
        if (run is null || RunStateMachine.IsTerminal(run.State))
        {
            return null;
        }

        var recorded = await db
            .ExecuteAsync(
                StuckRunSql.InsertRepair,
                new
                {
                    id = Guid.CreateVersion7(),
                    org_id = candidate.OrgId,
                    run_id = candidate.RunId,
                    action = candidate.Action,
                    interval = StuckRunSweeps.Interval,
                },
                cancellationToken)
            .ConfigureAwait(false);
        if (recorded == 0)
        {
            return null;
        }

        if (string.Equals(candidate.Action, StuckRunSweeps.ReconcileRetryAction, StringComparison.Ordinal))
        {
            await QueueRetryAsync(candidate.RunId, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteAlertAsync(candidate, run, cancellationToken).ConfigureAwait(false);
            orgScope.AfterCommit(EvidgateTelemetry.RecordRunStuck);
        }

        await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return candidate.Action;
    }

    /// <summary>Whether the scan named one of the two repair steps this build records.</summary>
    private static bool IsKnownAction(string action) =>
        string.Equals(action, StuckRunSweeps.ReconcileRetryAction, StringComparison.Ordinal)
        || string.Equals(action, StuckRunSweeps.StuckAlertAction, StringComparison.Ordinal);

    /// <summary>
    /// Queues the one reconcile retry in the run's own tenant scope, with the deadline sweep's payload and task type:
    /// the reconciler accepts it for the same overdue runs and decides them once, and the attempt's transition takes
    /// the run out of the scan.
    /// </summary>
    private Task<Guid> QueueRetryAsync(Guid runId, CancellationToken cancellationToken) =>
        outbox.EnqueueAsync(
            RunReconcileContract.OutboxTaskType,
            RunReconcileContract.DeadlinePayloadJson(runId),
            RunReconcileContract.AggregateType,
            runId,
            StuckRunSweeps.RetryIdempotencyKey(runId),
            cancellationToken);

    /// <summary>The alert row: one audit entry on the run, as the system actor, with the closed reason.</summary>
    private async Task WriteAlertAsync(StuckRunCandidate candidate, StuckRunRow run, CancellationToken cancellationToken)
    {
        using var unit = audit.BeginUnit();
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["reason"] = StuckRunSweeps.StuckRunReason,
        };
        audit.Describe(new AuditObject(
            "run",
            candidate.RunId.ToString("D"),
            Metadata: metadata,
            ProjectId: run.ProjectId));
        audit.Record(StuckRunSweeps.DriftDetectedAction, StuckRunSweeps.SystemActor);
        await audit.FlushAsync(candidate.OrgId, db, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(
        EventId = 2428,
        Level = LogLevel.Information,
        Message = "Stuck-run sweep queued {Retried} reconcile retry(ies), wrote {Alerted} stuck alert(s) and failed on {Failed} run(s) out of {Candidates} candidate(s) in a batch of at most {Limit} run(s)")]
    private partial void LogSwept(int retried, int alerted, int failed, int candidates, int limit);

    [LoggerMessage(
        EventId = 2434,
        Level = LogLevel.Warning,
        Message = "Stuck-run sweep could not repair run {RunId} of org {OrgId} ({ExceptionType}); the next tick offers it again")]
    private partial void LogRepairFailed(Guid orgId, Guid runId, string exceptionType);

    [LoggerMessage(
        EventId = 2429,
        Level = LogLevel.Warning,
        Message = "Stuck-run sweep alerted on run {RunId} of org {OrgId}: one reconcile retry left it past its deadline with no state change for a full interval")]
    private partial void LogAlerted(Guid orgId, Guid runId);
}
