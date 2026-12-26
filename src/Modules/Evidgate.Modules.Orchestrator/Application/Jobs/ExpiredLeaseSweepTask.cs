using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>One scheduled fire of the expired-lease scan: the cycle keys its tenant tasks.</summary>
internal sealed record ExpiredLeaseSweepPayload(string Cycle);

/// <summary>One organization's pass of the expired-lease sweep.</summary>
internal sealed record ExpiredLeaseOrgPayload(string Cycle);

/// <summary>Names and fixed bounds of the expired-lease sweep: the clock that frees a lease no agent came back to.</summary>
internal static class ExpiredLeaseSweeps
{
    /// <summary>The schedule's own name and the platform scan's task type.</summary>
    public const string ScheduleName = "expired_lease_sweep";

    /// <summary>The platform scan's task type: one per scheduled fire, tenants resolved from the definer.</summary>
    public const string ScanTaskType = "expired_lease_sweep";

    /// <summary>The per-organization task type the scan enqueues, one task per organization with work.</summary>
    public const string OrgTaskType = "expired_lease_sweep_org";

    /// <summary>Every minute: a dead agent's job is freed within about one lease length plus this tick.</summary>
    public const string Cron = "* * * * *";

    /// <summary>Organizations one scan enqueues from the definer, which clamps to the same bound.</summary>
    public const int MaxOrganizations = 500;

    /// <summary>Expired leases one keyset page names per organization.</summary>
    public const int LeaseBatch = 50;

    /// <summary>Closed runs one keyset page names per organization.</summary>
    public const int RunBatch = 50;

    /// <summary>Pages one organization takes per pass; a backlog beyond this waits for the next fire.</summary>
    public const int MaxPagesPerOrg = 4;

    /// <summary>The schedule that fires the platform scan on the maintenance queue.</summary>
    public static ScheduleDefinition Schedule { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: ScanTaskType,
        payloadFactory: fireAt => JsonSerializer.Serialize(new { cycle = Cycle(fireAt) }));

    /// <summary>The cycle of one fire: the UTC minute, so a repeated fire or retry of the same minute inserts nothing.</summary>
    public static string Cycle(DateTimeOffset fireAt) =>
        fireAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// One organization's task for a cycle. The key carries the task type, the organization and the cycle, so a
    /// second fire, worker or retry inserts nothing. Payload members are written in the snake case the task
    /// serializer reads.
    /// </summary>
    public static TaskEnqueue TenantTask(Guid orgId, string cycle) => new()
    {
        Queue = EvidgateSweeps.MaintenanceQueue,
        TaskType = OrgTaskType,
        OrgId = orgId,
        IdempotencyKey = string.Create(CultureInfo.InvariantCulture, $"{OrgTaskType}:{orgId:D}:{cycle}"),
        PayloadJson = JsonSerializer.Serialize(new { cycle }),
    };
}

/// <summary>
/// Platform task of the sweep's scheduled fire: reads the organizations with lease work from the definer as the
/// sweep role and enqueues one tenant task per organization; the tenant task does the work under its own scopes.
/// </summary>
internal sealed partial class ExpiredLeaseSweepScanTaskHandler(
    IWorkerSchedDataSource sweep,
    ITaskQueueWriter tasks,
    ILogger<ExpiredLeaseSweepScanTaskHandler> logger) : ITaskHandler<ExpiredLeaseSweepPayload>
{
    private const string DueSql = "select org_id from evidgate.orgs_with_job_lease_work(@limit)";

    /// <inheritdoc />
    public string TaskType => ExpiredLeaseSweeps.ScanTaskType;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ExpiredLeaseSweepPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var organizations = await ReadOrganizationsAsync(cancellationToken).ConfigureAwait(false);
        var enqueued = 0;
        foreach (var organization in organizations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = await tasks
                .EnqueueAsync(ExpiredLeaseSweeps.TenantTask(organization, payload.Cycle), cancellationToken)
                .ConfigureAwait(false);
            if (id is not null)
            {
                enqueued++;
            }
        }

        LogScan(payload.Cycle, organizations.Count, enqueued);
    }

    private async Task<List<Guid>> ReadOrganizationsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DueSql, connection);
        command.Parameters.AddWithValue("limit", ExpiredLeaseSweeps.MaxOrganizations);

        var organizations = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            organizations.Add(reader.GetGuid(0));
        }

        return organizations;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Expired lease sweep enqueued {Enqueued} of {Organizations} organization task(s) for cycle {Cycle}")]
    private partial void LogScan(string cycle, int organizations, int enqueued);
}

/// <summary>
/// One organization's pass of the expired-lease sweep: cancels the open jobs of runs already closed, ends overdue
/// hosted jobs in one bounded batch, then frees leases past their end. It opens its own scopes, one short
/// transaction per job or run, so a failing row or batch never stops the organization's other rows and a failing
/// organization never stops the other organizations' tasks.
/// Claim, heartbeat and this sweep lock the job row before its lease, and a lease is ended only once: the lock
/// holder re-reads its state and a moved lease is skipped. While the platform has stopped hosted execution, an
/// expired hosted job's run is canceled instead of the job going back to the queue.
/// </summary>
internal sealed partial class ExpiredLeaseSweepOrgTaskHandler(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    IOptions<JobLeaseOptions> options,
    IServiceScopeFactory scopeFactory,
    ILogger<ExpiredLeaseSweepOrgTaskHandler> logger) : ITransactionlessTaskHandler<ExpiredLeaseOrgPayload>
{
    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <inheritdoc />
    public string TaskType => ExpiredLeaseSweeps.OrgTaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ExpiredLeaseOrgPayload payload,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var changed = await SweepOrganizationAsync(orgId, cancellationToken).ConfigureAwait(false);
        LogSwept(orgId, changed);
    }

    /// <summary>Sweeps one organization only: closed runs' open jobs first, then overdue hosted jobs and expired leases.</summary>
    internal async Task<int> SweepOrganizationAsync(Guid organization, CancellationToken cancellationToken)
    {
        var failures = new List<Exception>();
        var canceled = await CancelClosedRunsAsync(organization, failures, cancellationToken).ConfigureAwait(false);
        var unclaimed = 0;
        try
        {
            unclaimed = await EndOverdueHostedAsync(organization, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // A failing hosted batch never keeps a dead agent's leases from being freed.
            failures.Add(exception);
        }
        var expired = await ExpireLeasesAsync(organization, failures, cancellationToken).ConfigureAwait(false);

        if (failures.Count > 0)
        {
            LogFailed(organization, failures.Count);
            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"expired lease sweep failed for {failures.Count} row(s) of one organization"),
                failures);
        }

        return canceled + unclaimed + expired;
    }

    /// <summary>Hosted jobs past their queue timeout end unschedulable; their runs then close without a result.</summary>
    private async Task<int> EndOverdueHostedAsync(Guid organization, CancellationToken cancellationToken)
    {
        await using var orgScope = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using var unit = audit.BeginUnit();
        var ended = (await db.QueryAsync<OverdueHostedRow>(
            HostedJobSql.EndOverdue,
            new { org_id = organization, batch = ExpiredLeaseSweeps.RunBatch },
            cancellationToken).ConfigureAwait(false)).ToList();
        foreach (var job in ended)
        {
            JobAudit.Record(
                audit,
                JobAudit.Unschedulable,
                SystemActor,
                JobAudit.Subject(job.JobId, job.RunId, job.ProjectId, JobRules.Unschedulable));
        }

        await audit.FlushAsync(organization, db, cancellationToken).ConfigureAwait(false);
        await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return ended.Count;
    }

    private async Task<int> CancelClosedRunsAsync(
        Guid organization,
        List<Exception> failures,
        CancellationToken cancellationToken)
    {
        var canceled = 0;
        Guid? afterRun = null;
        for (var page = 0; page < ExpiredLeaseSweeps.MaxPagesPerOrg; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var runs = await ReadClosedRunsAsync(organization, afterRun, cancellationToken).ConfigureAwait(false);
            if (runs.Count == 0)
            {
                break;
            }

            foreach (var run in runs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    canceled += await CancelRunAsync(organization, run, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // One failing run never holds up the org's other runs; its jobs stay open for retry.
                    failures.Add(exception);
                    LogRunFailed(organization, run.RunId, exception);
                }
            }

            afterRun = runs[^1].RunId;
            if (runs.Count < ExpiredLeaseSweeps.RunBatch)
            {
                break;
            }
        }

        return canceled;
    }

    private async Task<List<ClosedRunRow>> ReadClosedRunsAsync(
        Guid organization, Guid? afterRun, CancellationToken cancellationToken)
    {
        await using var reader = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        var rows = await db.QueryAsync<ClosedRunRow>(
            JobLeaseSql.ClosedRunCandidates,
            new { org_id = organization, after_run = afterRun, batch = ExpiredLeaseSweeps.RunBatch },
            cancellationToken).ConfigureAwait(false);
        return rows.ToList();
    }

    private async Task<int> CancelRunAsync(Guid organization, ClosedRunRow run, CancellationToken cancellationToken)
    {
        await using var orgScope = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        var locked = await db.QuerySingleOrDefaultAsync<ClosedRunRow>(
            JobLeaseSql.LockClosedRun,
            new { org_id = organization, run_id = run.RunId },
            cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return 0;
        }

        using var unit = audit.BeginUnit();
        var canceled = await JobCancellation.CancelOpenAsync(
            db, audit, SystemActor, (organization, locked.ProjectId, locked.RunId), cancellationToken)
            .ConfigureAwait(false);
        await audit.FlushAsync(organization, db, cancellationToken).ConfigureAwait(false);
        await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return canceled;
    }

    private async Task<int> ExpireLeasesAsync(
        Guid organization,
        List<Exception> failures,
        CancellationToken cancellationToken)
    {
        var expired = 0;
        DateTimeOffset? afterExpires = null;
        Guid? afterJob = null;
        for (var page = 0; page < ExpiredLeaseSweeps.MaxPagesPerOrg; page++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidates = await ReadExpiredAsync(organization, afterExpires, afterJob, cancellationToken)
                .ConfigureAwait(false);
            if (candidates.Count == 0)
            {
                break;
            }

            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    expired += await ExpireJobAsync(organization, candidate.JobId, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // The keyset moves past a failing job, so it cannot starve the org; retry picks it up later.
                    failures.Add(exception);
                    LogJobFailed(organization, candidate.JobId, exception);
                }
            }

            afterExpires = candidates[^1].ExpiresAt;
            afterJob = candidates[^1].JobId;
            if (candidates.Count < ExpiredLeaseSweeps.LeaseBatch)
            {
                break;
            }
        }

        return expired;
    }

    private async Task<List<ExpiredCandidateRow>> ReadExpiredAsync(
        Guid organization,
        DateTimeOffset? afterExpires,
        Guid? afterJob,
        CancellationToken cancellationToken)
    {
        await using var reader = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        var rows = await db.QueryAsync<ExpiredCandidateRow>(
            JobLeaseSql.ExpiredCandidates,
            new
            {
                org_id = organization,
                after_expires = afterExpires,
                after_job = afterJob,
                batch = ExpiredLeaseSweeps.LeaseBatch,
            },
            cancellationToken).ConfigureAwait(false);
        return rows.ToList();
    }

    private async Task<int> ExpireJobAsync(Guid organization, Guid jobId, CancellationToken cancellationToken)
    {
        await using var orgScope = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using var unit = audit.BeginUnit();
        var freed = await CancelStoppedHostedAsync(organization, jobId, cancellationToken).ConfigureAwait(false)
            ?? await JobLeaseExpiry.FreeAsync(
                db,
                audit,
                SystemActor,
                new LeaseExpiryScope(organization, null, jobId, 1, EvidgateTelemetry.JobLeaseSourceSweep),
                options.Value.MaxLeases,
                cancellationToken).ConfigureAwait(false);
        await audit.FlushAsync(organization, db, cancellationToken).ConfigureAwait(false);
        await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return freed;
    }

    /// <summary>
    /// Cancels the run of an expired, unfinished hosted job while the switch is closed, and answers the jobs
    /// canceled; null when the lease is freed as usual.
    /// </summary>
    private async ValueTask<int?> CancelStoppedHostedAsync(Guid organization, Guid jobId, CancellationToken cancellationToken)
    {
        var running = await db.QuerySingleOrDefaultAsync<ClosedRunRow>(
            HostedJobSql.ExpiredRunning,
            new { org_id = organization, job_id = jobId },
            cancellationToken).ConfigureAwait(false);
        if (running is null || await HostedExecution.IsOpenAsync(db, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        // The transition is a scoped service while a task handler is a singleton, so it comes from its own scope; it
        // joins the ambient tenant transaction and never commits.
        await using var transitionScope = scopeFactory.CreateAsyncScope();
        var moved = await transitionScope.ServiceProvider
            .GetRequiredService<IRunStateTransition>()
            .TransitionAsync(new TransitionRunStateCommand(running.RunId, RunStates.Canceled), cancellationToken)
            .ConfigureAwait(false);
        if (!moved.IsSuccess)
        {
            throw new InvalidOperationException($"run {running.RunId} could not be canceled: {moved.Error!.Code}");
        }

        return await JobCancellation.CancelOpenAsync(
            db, audit, SystemActor, (organization, running.ProjectId, running.RunId), cancellationToken,
            HostedExecution.StoppedReason).ConfigureAwait(false);
    }

    private sealed record ClosedRunRow(Guid RunId, Guid ProjectId);

    private sealed record ExpiredCandidateRow(DateTimeOffset ExpiresAt, Guid JobId);

    private sealed record OverdueHostedRow(Guid JobId, Guid RunId, Guid ProjectId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Expired lease sweep changed {Changed} job(s) of organization {Org}")]
    private partial void LogSwept(Guid org, int changed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Expired lease sweep failed for {Failed} row(s) of organization {Org}; its task retries")]
    private partial void LogFailed(Guid org, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Expired lease sweep failed to cancel the open jobs of org {Org} run {Run}")]
    private partial void LogRunFailed(Guid org, Guid run, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Expired lease sweep failed to expire a lease of org {Org} job {Job}")]
    private partial void LogJobFailed(Guid org, Guid job, Exception exception);
}
