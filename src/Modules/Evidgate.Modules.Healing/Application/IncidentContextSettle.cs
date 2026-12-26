using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Healing.Application;

/// <summary>Payload of the <c>healing.incident_context_settle</c> task: the fire carries no input.</summary>
internal sealed record IncidentContextSettlePayload;

/// <summary>How many organisations, runs and incidents one read takes; a fire pages through all of them.</summary>
internal sealed record IncidentContextSettleLimits(int Organizations, int Runs, int Incidents)
{
    public static IncidentContextSettleLimits Default { get; } = new(Organizations: 500, Runs: 200, Incidents: 200);
}

/// <summary>The name and schedule of the context settle.</summary>
internal static class IncidentContextSettle
{
    public const string TaskType = "healing.incident_context_settle";

    /// <summary>The schedule's own name; the fire key is <c>(schedule_name, fire_at)</c>, so one fire runs once.</summary>
    public const string ScheduleName = "incident-context-settle";

    /// <summary>Every five minutes: a late window is counted in minutes.</summary>
    public const string Cron = "*/5 * * * *";

    /// <summary>One fire starts no run after this long, so it finishes inside the task lease.</summary>
    public static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(200);

    public static ScheduleDefinition Schedule { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TaskType,
        payloadFactory: _ => "{}");

    public static IServiceCollection AddIncidentContextSettle(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IWorkerSchedDataSource, WorkerSchedDataSource>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(IncidentContextSettleLimits.Default);
        services.AddTaskHandler<IncidentContextSettlePayload, IncidentContextSettleTaskHandler>();
        services.AddTaskSchedule(Schedule);
        return services;
    }
}

/// <summary>
/// Platform task that closes the context of incidents whose run is past its late window. It reads the organisations
/// with pending incidents through the sweep role's definer and pages each one's pending runs by run id, so runs that
/// are not due yet never hide the ones behind them. Each run is its own transaction: a crash loses nothing, and a run
/// that cannot be settled holds back only itself. A run the freeze refuses twice in a row is closed without new links
/// once its incidents are a day old; until then it is logged and does not fail the fire: the next fire is the retry,
/// and failing would have the queue repeat the whole sweep for it. Any other failure fails the fire after the remaining
/// runs were tried.
/// </summary>
internal sealed partial class IncidentContextSettleTaskHandler(
    IWorkerSchedDataSource sweep,
    ITenantScopeFactory scopes,
    IServiceScopeFactory serviceScopes,
    IncidentContextSettleLimits limits,
    TimeProvider clock,
    ILogger<IncidentContextSettleTaskHandler> logger) : ITaskHandler<IncidentContextSettlePayload>
{
    private const string DueSql = "select org_id from evidgate.incident_context_settle_due(@after, @limit)";

    public string TaskType => IncidentContextSettle.TaskType;

    public bool RequiresTenant => false;

    public async ValueTask HandleAsync(
        IncidentContextSettlePayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var fire = new Fire(clock.GetUtcNow() + IncidentContextSettle.TimeBudget);
        Guid? after = null;
        while (clock.GetUtcNow() < fire.Deadline)
        {
            var due = await ReadDueAsync(after, cancellationToken).ConfigureAwait(false);
            await SettlePageAsync(due, fire, cancellationToken).ConfigureAwait(false);
            if (due.Count < limits.Organizations)
            {
                break;
            }

            after = due[^1];
        }

        LogSettled(fire.Settled, fire.Failed);
        if (fire.Failures.Count > 0)
        {
            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"incident context settle failed for {fire.Failures.Count} run(s) or organisation(s)"),
                fire.Failures);
        }
    }

    /// <summary>One page of runs per organisation per pass, so a large tenant does not make the others wait.</summary>
    private async Task SettlePageAsync(List<Guid> organizations, Fire fire, CancellationToken cancellationToken)
    {
        var cursors = organizations.ConvertAll(org => (Org: org, After: Guid.Empty));
        while (cursors.Count > 0 && clock.GetUtcNow() < fire.Deadline)
        {
            var next = new List<(Guid Org, Guid After)>();
            foreach (var (org, after) in cursors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (clock.GetUtcNow() >= fire.Deadline)
                {
                    break;
                }

                var runs = await ListRunsAsync(org, after, fire, cancellationToken).ConfigureAwait(false);
                foreach (var run in runs)
                {
                    await SettleRunAsync(org, run, fire, cancellationToken).ConfigureAwait(false);
                }

                if (runs.Count == limits.Runs)
                {
                    next.Add((org, runs[^1].RunId));
                }
            }

            cursors = next;
        }
    }

    private async Task<IReadOnlyList<PendingIncidentRun>> ListRunsAsync(
        Guid organization, Guid after, Fire fire, CancellationToken cancellationToken)
    {
        try
        {
            await using var tenant = await scopes
                .BeginAsync(organization, projectId: null, readOnlyTransaction: true, cancellationToken)
                .ConfigureAwait(false);
            await using var services = serviceScopes.CreateAsyncScope();
            return await services.ServiceProvider.GetRequiredService<IIncidentSettleStore>()
                .ListPendingRunsAsync(after, limits.Runs, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            fire.Failures.Add(exception);
            Fail(fire, organization, Guid.Empty, exception);
            return [];
        }
    }

    private async Task SettleRunAsync(
        Guid organization, PendingIncidentRun run, Fire fire, CancellationToken cancellationToken)
    {
        try
        {
            int settled;
            do
            {
                if (clock.GetUtcNow() >= fire.Deadline)
                {
                    return;
                }

                settled = await SettleBatchAsync(organization, run, cancellationToken).ConfigureAwait(false);
                fire.Settled += settled;
            }
            while (settled == limits.Incidents);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        // A failed transaction rolls back, so the run's incidents stay pending and the next fire tries them again.
        catch (InvalidOperationException exception)
        {
            // A refused run that is still too young to close lands here, and a queue retry could not close it either.
            Fail(fire, organization, run.RunId, exception);
        }
        catch (Exception exception)
        {
            fire.Failures.Add(exception);
            Fail(fire, organization, run.RunId, exception);
        }
    }

    // The freeze also refuses when a file changes between its read and its write, so one refusal is retried in a new
    // transaction; only the second one counts.
    private async Task<int> SettleBatchAsync(
        Guid organization, PendingIncidentRun run, CancellationToken cancellationToken)
    {
        try
        {
            return await SettleInTransactionAsync(organization, run, freezeRefused: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EvidenceFreezeRefusedException)
        {
            // Retried below, after the rollback.
        }

        try
        {
            return await SettleInTransactionAsync(organization, run, freezeRefused: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EvidenceFreezeRefusedException)
        {
            var closed = await SettleInTransactionAsync(organization, run, freezeRefused: true, cancellationToken)
                .ConfigureAwait(false);
            if (closed == 0)
            {
                throw;
            }

            LogClosedWithoutLinks(organization, run.RunId, closed);
            return closed;
        }
    }

    private async Task<int> SettleInTransactionAsync(
        Guid organization, PendingIncidentRun run, bool freezeRefused, CancellationToken cancellationToken)
    {
        await using var tenant = await scopes
            .BeginAsync(organization, projectId: null, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        await using var services = serviceScopes.CreateAsyncScope();
        var settled = await services.ServiceProvider.GetRequiredService<SettleRunIncidentsHandler>()
            .Handle(
                new SettleRunIncidents(run.ProjectId, run.RunId, limits.Incidents, freezeRefused), cancellationToken)
            .ConfigureAwait(false);
        if (settled > 0)
        {
            await tenant.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return settled;
    }

    private void Fail(Fire fire, Guid organization, Guid run, Exception exception)
    {
        fire.Failed++;
        LogRunFailed(organization, run, exception.GetType().Name, (exception as PostgresException)?.SqlState);
    }

    private async Task<List<Guid>> ReadDueAsync(Guid? after, CancellationToken cancellationToken)
    {
        await using var connection = await sweep.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(DueSql, connection);
        command.Parameters.Add(new NpgsqlParameter<Guid?>("after", NpgsqlTypes.NpgsqlDbType.Uuid) { TypedValue = after });
        command.Parameters.AddWithValue("limit", limits.Organizations);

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

        public int Failed { get; set; }

        public List<Exception> Failures { get; } = [];

        public int Settled { get; set; }
    }

    [LoggerMessage(
        EventId = 8652,
        Level = LogLevel.Information,
        Message = "Incident context settle closed {Settled} incident(s), {Failed} run(s) failed")]
    private partial void LogSettled(int settled, int failed);

    [LoggerMessage(
        EventId = 8653,
        Level = LogLevel.Warning,
        Message = "Incident context settle failed for organisation {Org}, run {Run} ({ExceptionType}, SQL state {SqlState}); it continues with the next")]
    private partial void LogRunFailed(Guid org, Guid run, string exceptionType, string? sqlState);

    [LoggerMessage(
        EventId = 8654,
        Level = LogLevel.Warning,
        Message = "The evidence freeze refuses run {Run} of organisation {Org}; {Closed} incident(s) were closed without new links")]
    private partial void LogClosedWithoutLinks(Guid org, Guid run, int closed);
}
