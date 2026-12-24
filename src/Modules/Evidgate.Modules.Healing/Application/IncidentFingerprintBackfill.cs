using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Payload of the <c>healing.incident_fingerprint_backfill</c> task: the fire carries no input.</summary>
internal sealed record IncidentFingerprintBackfillPayload;

/// <summary>The name, schedule and batch bounds of the fingerprint backfill.</summary>
internal static class IncidentFingerprintBackfill
{
    public const string TaskType = "healing.incident_fingerprint_backfill";

    /// <summary>The schedule's own name; the fire key is <c>(schedule_name, fire_at)</c>, so one fire runs once.</summary>
    public const string ScheduleName = "incident-fingerprint-backfill";

    /// <summary>Hourly: it only fills incidents captured before fingerprints existed, and finds nothing afterwards.</summary>
    public const string Cron = "0 * * * *";

    /// <summary>The most incidents one tenant transaction fills.</summary>
    public const int BatchSize = 500;

    /// <summary>The most organisations one fire takes.</summary>
    public const int MaxOrganizations = 500;

    /// <summary>One fire starts no batch after this long, so it finishes inside the task lease.</summary>
    public static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(200);

    public static ScheduleDefinition Schedule { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TaskType,
        payloadFactory: _ => "{}");

    public static IServiceCollection AddIncidentFingerprintBackfill(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IWorkerSchedDataSource, WorkerSchedDataSource>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddTaskHandler<IncidentFingerprintBackfillPayload, IncidentFingerprintBackfillTaskHandler>();
        services.AddTaskSchedule(Schedule);
        return services;
    }
}

/// <summary>
/// Platform task that fingerprints incidents captured before fingerprints existed: it reads the organisations with such
/// incidents through the sweep role's definer, then fills each in short tenant transactions of bounded batches. Rows are
/// locked with skip-locked and written only while they have no version, so a repeat or a second worker writes nothing
/// twice. No audit row is written: the value is derived from what the row already holds.
/// </summary>
internal sealed partial class IncidentFingerprintBackfillTaskHandler(
    IWorkerSchedDataSource sweep,
    ITenantScopeFactory scopes,
    IServiceScopeFactory serviceScopes,
    IncidentFingerprintRegistry fingerprints,
    TimeProvider clock,
    ILogger<IncidentFingerprintBackfillTaskHandler> logger) : ITaskHandler<IncidentFingerprintBackfillPayload>
{
    private const string DueSql = "select org_id from evidgate.incident_fingerprint_due(@limit)";

    public string TaskType => IncidentFingerprintBackfill.TaskType;

    public bool RequiresTenant => false;

    public async ValueTask HandleAsync(
        IncidentFingerprintBackfillPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var due = await ReadDueAsync(cancellationToken).ConfigureAwait(false);
        var fire = new Fire(clock.GetUtcNow() + IncidentFingerprintBackfill.TimeBudget);

        // One batch per organisation per pass, so a large tenant does not make the others wait for it.
        while (due.Count > 0 && clock.GetUtcNow() < fire.Deadline)
        {
            due = await FillPassAsync(due, fire, cancellationToken).ConfigureAwait(false);
        }

        LogFilled(fire.Written, fire.Reached.Count, fire.Failures.Count);
        if (fire.Failures.Count > 0)
        {
            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"incident fingerprint backfill failed for {fire.Failures.Count} organisation(s)"),
                fire.Failures);
        }
    }

    /// <summary>One batch for each organisation; the ones whose batch came back full are returned for the next pass.</summary>
    private async Task<List<Guid>> FillPassAsync(List<Guid> due, Fire fire, CancellationToken cancellationToken)
    {
        var more = new List<Guid>();
        foreach (var organization in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (clock.GetUtcNow() >= fire.Deadline)
            {
                break;
            }

            fire.Reached.Add(organization);
            try
            {
                var rows = await FillBatchAsync(organization, cancellationToken).ConfigureAwait(false);
                fire.Written += rows;
                if (rows == IncidentFingerprintBackfill.BatchSize)
                {
                    more.Add(organization);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // One failing organisation does not starve the others; its rows stay due and the task fails at the end.
                fire.Failures.Add(exception);
                LogOrganizationFailed(
                    organization, exception.GetType().Name, (exception as PostgresException)?.SqlState);
            }
        }

        return more;
    }

    private async Task<int> FillBatchAsync(Guid organization, CancellationToken cancellationToken)
    {
        await using var tenant = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        await using var services = serviceScopes.CreateAsyncScope();
        var store = services.ServiceProvider.GetRequiredService<IIncidentContextStore>();
        var pending = await store.LockUnfingerprintedAsync(IncidentFingerprintBackfill.BatchSize, cancellationToken)
            .ConfigureAwait(false);
        if (pending.Count == 0)
        {
            return 0;
        }

        var computed = pending
            .Select(row => (row.Id, fingerprints.Compute(new IncidentFingerprintInput(
                row.CaseId, row.ErrorClass, row.LocatorStrategy, row.OldLocator, row.OldLocatorName,
                row.LocatorAction, row.ErrorText))))
            .ToList();
        var written = await store.WriteFingerprintsAsync(computed, cancellationToken).ConfigureAwait(false);
        await tenant.CommitAsync(cancellationToken).ConfigureAwait(false);
        return written;
    }

    private async Task<List<Guid>> ReadDueAsync(CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DueSql, connection);
        command.Parameters.AddWithValue("limit", IncidentFingerprintBackfill.MaxOrganizations);

        var organizations = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            organizations.Add(reader.GetGuid(0));
        }

        return organizations;
    }

    /// <summary>What one fire has done so far.</summary>
    private sealed class Fire(DateTimeOffset deadline)
    {
        public DateTimeOffset Deadline { get; } = deadline;

        public HashSet<Guid> Reached { get; } = [];

        public List<Exception> Failures { get; } = [];

        public int Written { get; set; }
    }

    [LoggerMessage(
        EventId = 8650,
        Level = LogLevel.Information,
        Message = "Incident fingerprint backfill wrote {Written} incident(s) over {Organizations} organisation(s), {Failed} failed")]
    private partial void LogFilled(int written, int organizations, int failed);

    [LoggerMessage(
        EventId = 8651,
        Level = LogLevel.Warning,
        Message = "Incident fingerprint backfill failed for organisation {Org} ({ExceptionType}, SQL state {SqlState}); it continues with the next")]
    private partial void LogOrganizationFailed(Guid org, string exceptionType, string? sqlState);
}
