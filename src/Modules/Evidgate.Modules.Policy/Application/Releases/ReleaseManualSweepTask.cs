using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Policy.Application.Releases;

/// <summary>One page of the active-release sweep after a manual policy activation.</summary>
/// <param name="ProjectId">The project whose policy was activated.</param>
/// <param name="RevisionId">The activated policy revision.</param>
/// <param name="After">The last release id of the previous page, or null for the first page.</param>
internal sealed record ReleaseManualSweepPayload(Guid ProjectId, Guid RevisionId, Guid? After);

/// <summary>
/// Walks one keyset page of the project's active releases and enqueues the ones whose newest decision is missing or
/// was stored under another policy revision. Redelivery rewrites no decision and meets the task queue's dedupe keys.
/// </summary>
internal sealed class ReleaseManualSweepTaskHandler(
    IServiceScopeFactory serviceScopes,
    ITaskQueueWriter writer,
    IOptions<TasksOptions> tasks)
    : ITaskHandler<ReleaseManualSweepPayload>
{
    /// <summary>The releases one sweep task reads; a full page enqueues the next one.</summary>
    internal const int PageSize = 100;

    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <inheritdoc />
    public string TaskType => ReleaseAggregateContract.ManualSweepTaskType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(ReleaseManualSweepPayload payload, ITenantScope? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (scope is null)
        {
            throw new InvalidOperationException("the manual policy sweep task ran without a tenant scope");
        }

        await using var services = serviceScopes.CreateAsyncScope();
        var db = services.ServiceProvider.GetRequiredService<ITenantDb>();
        var releases = services.ServiceProvider.GetRequiredService<IReleaseAggregationReader>();
        var active = await db.ScalarAsync<int?>(
            ReleaseDecisionSql.ActiveRevisionExists,
            new { org_id = scope.OrgId, project_id = payload.ProjectId, revision_id = payload.RevisionId },
            cancellationToken).ConfigureAwait(false);
        if (active is null)
        {
            return;
        }

        var page = await releases.GetActiveReleaseIdsAsync(payload.ProjectId, payload.After, PageSize, cancellationToken).ConfigureAwait(false);
        if (page.Count == 0)
        {
            return;
        }

        var needed = await db.QueryAsync<Guid>(
            ReleaseDecisionSql.ReleasesNeedingAggregation,
            new { org_id = scope.OrgId, ids = page.ToArray(), revision_id = payload.RevisionId },
            cancellationToken).ConfigureAwait(false);
        foreach (var releaseId in needed)
        {
            await EnqueueAsync(
                scope,
                ReleaseAggregateContract.ActivatedTaskType,
                JsonSerializer.Serialize(new { release_id = releaseId }),
                $"policy:release-aggregate:activated:{payload.RevisionId:D}:{releaseId:D}",
                cancellationToken).ConfigureAwait(false);
        }

        if (page.Count == PageSize)
        {
            var next = new ReleaseManualSweepPayload(payload.ProjectId, payload.RevisionId, page[^1]);
            await EnqueueAsync(
                scope,
                ReleaseAggregateContract.ManualSweepTaskType,
                JsonSerializer.Serialize(next, PayloadOptions),
                $"policy:release-manual-sweep:{payload.RevisionId:D}:{page[^1]:D}",
                cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<Guid?> EnqueueAsync(
        ITenantScope scope,
        string taskType,
        string payloadJson,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        writer.EnqueueAsync(
            scope.Connection,
            scope.Transaction,
            new TaskEnqueue
            {
                Queue = TaskQueueRouting.QueueFor(tasks.Value, taskType),
                TaskType = taskType,
                PayloadJson = payloadJson,
                IdempotencyKey = idempotencyKey,
                OrgId = scope.OrgId,
            },
            cancellationToken);
}
