using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Orchestrator.Application.Sweeps;

/// <summary>One scheduled fire of the consistency sweep: the cycle keys its tenant tasks.</summary>
internal sealed record ConsistencySweepPayload(string Cycle);

/// <summary>One organization's pass of the consistency sweep.</summary>
internal sealed record ConsistencySweepOrgPayload(string Cycle);

/// <summary>Names and fixed bounds of the consistency sweep: the one tick every module's repair shares.</summary>
internal static class ConsistencySweeps
{
    /// <summary>The schedule's own name and the platform scan's task type.</summary>
    public const string ScheduleName = "consistency_sweep";

    /// <summary>The platform scan's task type: one per scheduled fire, organizations paged from the definer.</summary>
    public const string ScanTaskType = "consistency_sweep";

    /// <summary>The per-organization task type the scan enqueues.</summary>
    public const string OrgTaskType = "consistency_sweep_org";

    /// <summary>Hourly, at a minute no other hourly schedule uses.</summary>
    public const string Cron = "47 * * * *";

    /// <summary>Organizations one scan page reads.</summary>
    public const int OrgBatch = 200;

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
    /// second fire, worker or retry inserts nothing.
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
/// Platform task of the sweep's scheduled fire: pages the organizations as the sweep role and enqueues one tenant task
/// each; the tenant task does the work under its own scopes.
/// </summary>
internal sealed partial class ConsistencySweepScanTaskHandler(
    IWorkerSchedDataSource sweep,
    ITaskQueueWriter tasks,
    ILogger<ConsistencySweepScanTaskHandler> logger) : ITaskHandler<ConsistencySweepPayload>
{
    // The audit definer lists every organization with an audit trail, which creating one already writes.
    private const string OrgSql = "select evidgate.audit_org_ids(@after, @limit)";

    /// <inheritdoc />
    public string TaskType => ConsistencySweeps.ScanTaskType;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ConsistencySweepPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        Guid? after = null;
        var organizations = 0;
        var enqueued = 0;
        while (true)
        {
            var page = await ReadOrganizationsAsync(after, cancellationToken).ConfigureAwait(false);
            foreach (var organization in page)
            {
                var id = await tasks
                    .EnqueueAsync(ConsistencySweeps.TenantTask(organization, payload.Cycle), cancellationToken)
                    .ConfigureAwait(false);
                enqueued += id is null ? 0 : 1;
            }

            organizations += page.Count;
            if (page.Count < ConsistencySweeps.OrgBatch)
            {
                break;
            }

            after = page[^1];
        }

        LogScan(payload.Cycle, organizations, enqueued);
    }

    private async Task<List<Guid>> ReadOrganizationsAsync(Guid? after, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(OrgSql, connection);
        command.Parameters.AddWithValue("after", (object?)after ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", ConsistencySweeps.OrgBatch);

        var organizations = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            organizations.Add(reader.GetGuid(0));
        }

        return organizations;
    }

    [LoggerMessage(EventId = 2485, Level = LogLevel.Information, Message = "Consistency sweep enqueued {Enqueued} of {Organizations} organization task(s) for cycle {Cycle}")]
    private partial void LogScan(string cycle, int organizations, int enqueued);
}

/// <summary>
/// One organization's pass: every registered participant runs in its own DI scope and its own write tenant transaction,
/// committed here, so one whose pass throws rolls back only its own writes and the others still run. The task then fails,
/// so the queue retries it; participants are idempotent by contract of repairing only what is missing.
/// </summary>
internal sealed partial class ConsistencySweepOrgTaskHandler(
    IServiceScopeFactory serviceScopes,
    ITenantScopeFactory scopes,
    ILogger<ConsistencySweepOrgTaskHandler> logger) : ITransactionlessTaskHandler<ConsistencySweepOrgPayload>
{
    /// <inheritdoc />
    public string TaskType => ConsistencySweeps.OrgTaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ConsistencySweepOrgPayload payload,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var failures = new List<Exception>();
        var index = 0;
        while (await RunParticipantAsync(index, orgId, failures, cancellationToken).ConfigureAwait(false))
        {
            index++;
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"consistency sweep failed for {failures.Count} participant(s) of one organization"),
                failures);
        }
    }

    // False once every participant has run. Participants are scoped, so each one is resolved from a scope of its own.
    private async Task<bool> RunParticipantAsync(
        int index,
        Guid orgId,
        List<Exception> failures,
        CancellationToken cancellationToken)
    {
        await using var services = serviceScopes.CreateAsyncScope();
        var participant = services.ServiceProvider.GetServices<IConsistencySweepParticipant>().ElementAtOrDefault(index);
        if (participant is null)
        {
            return false;
        }

        try
        {
            await using var tenant = await scopes
                .BeginAsync(orgId, projectId: null, readOnlyTransaction: false, cancellationToken)
                .ConfigureAwait(false);
            var repaired = await participant.SweepAsync(orgId, cancellationToken).ConfigureAwait(false);
            await tenant.CommitAsync(cancellationToken).ConfigureAwait(false);
            EvidgateTelemetry.RecordConsistencySweep(participant.Name, EvidgateTelemetry.ConsistencySweepOk);
            LogSwept(participant.Name, orgId, repaired);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
            EvidgateTelemetry.RecordConsistencySweep(participant.Name, EvidgateTelemetry.ConsistencySweepFailed);
            LogFailed(participant.Name, orgId, exception);
        }

        return true;
    }

    [LoggerMessage(EventId = 2486, Level = LogLevel.Error, Message = "Consistency sweep participant {Participant} failed for organization {Org}; its writes rolled back and the task retries")]
    private partial void LogFailed(string participant, Guid org, Exception exception);

    [LoggerMessage(EventId = 2487, Level = LogLevel.Debug, Message = "Consistency sweep participant {Participant} made {Repaired} repair(s) in organization {Org}")]
    private partial void LogSwept(string participant, Guid org, int repaired);
}
