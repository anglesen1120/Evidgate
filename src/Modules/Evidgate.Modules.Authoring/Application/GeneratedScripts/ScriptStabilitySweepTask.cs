using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>Payload of the <c>script-stability-sweep</c> task: the fire carries no input, the database clock decides who is due.</summary>
internal sealed record ScriptStabilitySweepPayload;

/// <summary>The name, schedule and batch bounds of the script stability sweep.</summary>
internal static class ScriptStabilitySweep
{
    /// <summary>The schedule's own name; the fire key is <c>(schedule_name, fire_at)</c>, so one fire runs once.</summary>
    public const string ScheduleName = "script-stability-sweep";

    /// <summary>The task type the handler serves.</summary>
    public const string TaskType = "authoring_script_stability_sweep";

    /// <summary>Hourly: a finished run's evidence is applied without a stability-check call in between.</summary>
    public const string Cron = "0 * * * *";

    /// <summary>Pending rows the due definer reads per batch; it clamps to the same bound.</summary>
    public const int BatchSize = 500;

    /// <summary>Batches one fire runs; a backlog beyond this waits for the next fire.</summary>
    public const int MaxBatches = 20;

    /// <summary>One fire starts no refresh after this long, so it finishes inside the task lease.</summary>
    public static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(200);

    /// <summary>The schedule that fires this task on the maintenance queue.</summary>
    public static ScheduleDefinition Schedule { get; } = new(
        name: ScheduleName,
        cron: Cron,
        queue: EvidgateSweeps.MaintenanceQueue,
        taskType: TaskType,
        payloadFactory: _ => "{}");
}

/// <summary>
/// Platform task that applies each finished pinned run to its script's stability: it reads the scripts behind the
/// oldest pending pins through the sweep role's definer, opens one short tenant scope per script, refreshes it,
/// records an audit row when its state moved and commits. A failing script or org has its pending rows pushed past
/// the fire's start in a fresh scope, so it cannot starve the others; the fire then throws one aggregate.
/// </summary>
/// <param name="sweepStore">The sweep-role reads (database clock and due scripts).</param>
/// <param name="scopes">Opens one short tenant scope per script.</param>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="audit">The audit trail; a state move records one entry under the system actor.</param>
/// <param name="serviceScopes">Creates the scope the scoped stability evaluator resolves from.</param>
/// <param name="clock">Measures the time budget of one fire.</param>
/// <param name="logger">Where counts and failed script ids land; never content or a title.</param>
internal sealed partial class ScriptStabilitySweepTaskHandler(
    ScriptStabilitySweepStore sweepStore,
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    IServiceScopeFactory serviceScopes,
    TimeProvider clock,
    ILogger<ScriptStabilitySweepTaskHandler> logger) : ITaskHandler<ScriptStabilitySweepPayload>
{
    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <inheritdoc />
    public string TaskType => ScriptStabilitySweep.TaskType;

    /// <inheritdoc />
    public bool RequiresTenant => false;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        ScriptStabilitySweepPayload payload,
        ITenantScope? scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var before = await sweepStore.ClockAsync(cancellationToken).ConfigureAwait(false);
        List<Guid>? failedScriptIds = null;
        List<Exception>? failures = null;
        var refreshed = 0;
        var changed = 0;
        var deadline = clock.GetUtcNow() + ScriptStabilitySweep.TimeBudget;
        var expired = false;

        for (var batch = 0; batch < ScriptStabilitySweep.MaxBatches && !expired; batch++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var due = await sweepStore.DueAsync(before, ScriptStabilitySweep.BatchSize, cancellationToken).ConfigureAwait(false);
            if (due.Count == 0)
            {
                break;
            }

            foreach (var item in due)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (clock.GetUtcNow() >= deadline)
                {
                    // The oldest check goes first, so the next fire continues where this one stopped.
                    expired = true;
                    break;
                }

                try
                {
                    refreshed++;
                    if (await RefreshAsync(item, cancellationToken).ConfigureAwait(false))
                    {
                        changed++;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    (failedScriptIds ??= []).Add(item.ScriptId);
                    (failures ??= []).Add(exception);
                    LogScriptFailed(item.OrgId, item.ScriptId, exception);
                    await TouchAfterFailureAsync(item, failures, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (failures is not null)
        {
            throw new AggregateException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"script stability sweep failed for {failures.Count} script(s): {string.Join(", ", failedScriptIds!)}"),
                failures);
        }

        LogSwept(refreshed, changed);
    }

    private async Task<bool> RefreshAsync(ScriptStabilityDue item, CancellationToken cancellationToken)
    {
        await using var orgScope = await scopes
            .BeginAsync(item.OrgId, item.ProjectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        await using var serviceScope = serviceScopes.CreateAsyncScope();
        var evaluator = serviceScope.ServiceProvider.GetRequiredService<ScriptStabilityEvaluator>();
        var outcome = await evaluator.RefreshAsync(item.ProjectId, item.ScriptId, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            // The script is gone; moving its pins past the fire start keeps the due read from offering it forever.
            await TouchPendingAsync(item, cancellationToken).ConfigureAwait(false);
            await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (string.Equals(outcome.State, outcome.PreviousState, StringComparison.Ordinal))
        {
            await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject(
            "generated_script",
            item.ScriptId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["from_state"] = outcome.PreviousState,
                ["to_state"] = outcome.State,
                ["signal"] = outcome.Signal,
                ["greens"] = outcome.Greens.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: item.ProjectId));
        audit.Record("authoring.script.stability", SystemActor);
        await audit.FlushAsync(item.OrgId, db, cancellationToken).ConfigureAwait(false);
        await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task TouchAfterFailureAsync(
        ScriptStabilityDue item,
        List<Exception> failures,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var orgScope = await scopes
                .BeginAsync(item.OrgId, item.ProjectId, readOnlyTransaction: false, cancellationToken)
                .ConfigureAwait(false);
            await TouchPendingAsync(item, cancellationToken).ConfigureAwait(false);
            await orgScope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private Task<int> TouchPendingAsync(ScriptStabilityDue item, CancellationToken cancellationToken) =>
        db.ExecuteAsync(
            ScriptStabilitySql.TouchAllPending,
            new { org_id = item.OrgId, project_id = item.ProjectId, script_id = item.ScriptId },
            cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Script stability sweep refreshed {Refreshed} script(s) and moved {Changed} state(s)")]
    private partial void LogSwept(int refreshed, int changed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Script stability sweep failed for org {Org} script {Script}")]
    private partial void LogScriptFailed(Guid org, Guid script, Exception exception);
}

/// <summary>One script the due definer proposes for a stability refresh.</summary>
/// <param name="OrgId">The tenant of the script.</param>
/// <param name="ProjectId">The project of the script.</param>
/// <param name="ScriptId">The script with pending pins.</param>
internal sealed record ScriptStabilityDue(Guid OrgId, Guid ProjectId, Guid ScriptId);
