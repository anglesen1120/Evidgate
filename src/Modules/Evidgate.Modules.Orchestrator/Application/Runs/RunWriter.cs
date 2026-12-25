using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>What a new run stores, decided by its command before the first write.</summary>
internal sealed record NewRun(
    Guid Id,
    Guid OrgId,
    Guid ProjectId,
    Guid ManifestId,
    Guid? PolicyRevisionId,
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId,
    string Components,
    TimeSpan CollectionTimeout,
    int LateWindowMinutes,
    RunIdentity Identity,
    string? CaptureConfig,
    Guid? ParentRunId = null,
    string? RerunScope = null,
    Guid? SourceEvidenceRevisionId = null,
    IReadOnlyDictionary<string, string>? AuditMetadata = null,
    string Origin = "unknown",
    string? TestCommit = null);

/// <summary>
/// The one writer of a new run, so every way of creating one commits the same rows: <c>run</c>, its planned
/// executions, one <c>producer_slot</c> per shard, the <c>run.created</c> outbox row and the audit description. It
/// runs on the caller's tenant transaction; a failure <see cref="Result"/> leaves no row.
/// </summary>
internal sealed class RunWriter(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IProducerRegistry producers,
    IOutboxWriter outbox,
    IAuditTrail audit)
{
    /// <summary>The outbox task type of the create event (00 §5.3); 05.3.1 owns its handler.</summary>
    internal const string RunCreatedTaskType = "orchestrator.run.created";

    /// <param name="run">The run row's values.</param>
    /// <param name="writeExecutions">Writes the planned executions and answers the 1-based shard indexes to open.</param>
    /// <param name="afterSlots">The caller's own writes that belong between the slots and the event; a refusal rolls the run back.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async ValueTask<Result> WriteAsync(
        NewRun run,
        Func<CancellationToken, ValueTask<Result<IReadOnlyList<int>>>> writeExecutions,
        Func<CancellationToken, ValueTask<Result>>? afterSlots,
        CancellationToken cancellationToken)
    {
        var identity = run.Identity;
        await db.ExecuteAsync(
            OrchestratorSql.InsertRun,
            new
            {
                id = run.Id,
                org_id = run.OrgId,
                project_id = run.ProjectId,
                manifest_id = run.ManifestId,
                policy_revision_id = run.PolicyRevisionId,
                suite_revision_id = run.SuiteRevisionId,
                environment_revision_id = run.EnvironmentRevisionId,
                components = run.Components,
                collection_timeout = run.CollectionTimeout,
                late_window_minutes = run.LateWindowMinutes,
                ref_kind = identity.RefKind,
                ref_name = identity.RefName,
                pr_number = identity.PrNumber,
                head_sha = identity.HeadSha,
                base_sha = identity.BaseSha,
                trigger_event = identity.TriggerEvent,
                is_fork = identity.IsFork,
                unverified_ref = identity.UnverifiedRef,
                capture_config = run.CaptureConfig,
                parent_run_id = run.ParentRunId,
                rerun_scope = run.RerunScope,
                source_evidence_revision_id = run.SourceEvidenceRevisionId,
                origin = run.Origin,
                test_commit = run.TestCommit,
            },
            cancellationToken).ConfigureAwait(false);

        var shards = await writeExecutions(cancellationToken).ConfigureAwait(false);
        if (!shards.IsSuccess)
        {
            return Result.Failure(shards.Error!);
        }

        // Inside this transaction (T9/T13): the slots' commit is what makes the run `queued`.
        var slots = await producers.RegisterSlotsAsync(run.Id, shards.Value, cancellationToken).ConfigureAwait(false);
        if (!slots.IsSuccess)
        {
            return Result.Failure(slots.Error!);
        }

        if (afterSlots is not null)
        {
            var after = await afterSlots(cancellationToken).ConfigureAwait(false);
            if (!after.IsSuccess)
            {
                return Result.Failure(after.Error!);
            }
        }

        await outbox.EnqueueAsync(
            RunCreatedTaskType,
            JsonSerializer.Serialize(new
            {
                run_id = run.Id,
                project_id = run.ProjectId,
                manifest_id = run.ManifestId,
                // The identity block travels with the event, so consumers need no second lookup.
                @ref = new
                {
                    kind = identity.RefKind,
                    name = identity.RefName,
                    pr_number = identity.PrNumber,
                    head_sha = identity.HeadSha,
                    base_sha = identity.BaseSha,
                    trigger_event = identity.TriggerEvent,
                    is_fork = identity.IsFork,
                },
                unverified_ref = identity.UnverifiedRef,
            }),
            "run",
            run.Id,
            $"orchestrator:run:{run.Id}:created",
            cancellationToken).ConfigureAwait(false);

        audit.Describe(new AuditObject("run", run.Id.ToString("D"), ProjectId: run.ProjectId, Metadata: run.AuditMetadata));

        scopes.Require().AfterCommit(() =>
            EvidgateTelemetry.RecordRunCreated(identity.TriggerEvent, identity.IsFork, identity.UnverifiedRef));

        return Result.Success();
    }
}
