using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>
/// Handler of <see cref="RerunRunCommand"/> (05.5.1): locks the parent run, copies its pinned inputs and writes a new
/// run with its planned executions, producer slots and audit entry in the same tenant transaction. A full rerun
/// derives the whole manifest through <see cref="RunPlanDeriver"/>; a failed-subset rerun selects the parent's
/// latest-attempt failed, timed_out, error or blocked planned executions on the server in one set-based insert.
/// </summary>
[AuditedAction("run.rerun")]
[Permission(Permissions.Run.Create)]
internal sealed class RerunRunCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ICatalogContracts catalog,
    RunWriter writer,
    IOptions<IngestionLimits> ingestionLimits)
    : ICommandHandler<RerunRunCommand, Result<RunRerunCreated>>
{
    private const string ScopeMember = "rerun_scope";
    private const string InvalidValue = "invalid_value";

    /// <inheritdoc />
    public async ValueTask<Result<RunRerunCreated>> Handle(RerunRunCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(RerunRunCommand));

        var parsedScope = ParseScope(command.Body);
        if (!parsedScope.IsSuccess)
        {
            return Result.Failure<RunRerunCreated>(parsedScope.Error!);
        }

        var scope = scopes.Require();
        var parent = await db.QuerySingleOrDefaultAsync<ParentRunRow>(
                RerunRunSql.LockParentRun,
                new { run_id = command.ParentRunId, org_id = scope.OrgId },
                cancellationToken)
            .ConfigureAwait(false);
        if (parent is null || OrchestratorScope.Project(parent.ProjectId, principals, tenant) is not null)
        {
            return Result.Failure<RunRerunCreated>(OrchestratorErrors.RunNotFound);
        }

        var rerunScope = parsedScope.Value;
        if (rerunScope == "failed_subset" && parent.CurrentEvidenceRevisionId is null)
        {
            return Result.Failure<RunRerunCreated>(OrchestratorErrors.NoSourceRevision);
        }

        var runId = Guid.CreateVersion7();
        PlannedSet? planned = null;
        Guid? sourceEvidenceRevisionId = parent.CurrentEvidenceRevisionId;
        if (rerunScope == "full")
        {
            var document = await db.QuerySingleOrDefaultAsync<string>(
                    RerunRunSql.ManifestDocument,
                    new { org_id = parent.OrgId, project_id = parent.ProjectId, manifest_id = parent.ManifestId },
                    cancellationToken)
                .ConfigureAwait(false);
            if (document is null)
            {
                return Result.Failure<RunRerunCreated>(OrchestratorErrors.ManifestNotFound);
            }

            var (derived, refusal) = await RunPlanDeriver
                .DeriveAsync(catalog, parent.ProjectId, document, ingestionLimits.Value, cancellationToken)
                .ConfigureAwait(false);
            if (derived is null)
            {
                return Result.Failure<RunRerunCreated>(refusal!);
            }

            planned = derived;
        }

        var identity = new RunIdentity(
            parent.RefKind,
            parent.RefName,
            parent.PrNumber,
            parent.HeadSha,
            parent.BaseSha,
            parent.TriggerEvent,
            parent.IsFork,
            parent.UnverifiedRef);
        var captureConfig = parent.CaptureConfig is null
            ? null
            : RunCaptureConfig.RewriteRunId(parent.CaptureConfig, runId);
        var metadata = BuildAuditMetadata(parent.Id, rerunScope, sourceEvidenceRevisionId);
        var run = new NewRun(
            runId,
            parent.OrgId,
            parent.ProjectId,
            parent.ManifestId,
            parent.PolicyRevisionId,
            parent.SuiteRevisionId,
            parent.EnvironmentRevisionId,
            parent.Components,
            TimeSpan.FromTicks(parent.CollectionTimeoutMicroseconds * 10),
            parent.LateWindowMinutes,
            identity,
            captureConfig,
            parent.Id,
            rerunScope,
            sourceEvidenceRevisionId,
            metadata);

        async ValueTask<Result<IReadOnlyList<int>>> WriteExecutionsAsync(CancellationToken token)
        {
            if (planned is not null)
            {
                await db.ExecuteAsync(
                    OrchestratorSql.InsertPlannedExecutions,
                    new { org_id = parent.OrgId, run_id = runId, rows = planned.RowsJson },
                    token).ConfigureAwait(false);
                return Result.Success<IReadOnlyList<int>>(Enumerable.Range(1, planned.ShardCount).ToArray());
            }

            var shardIndexes = await db.QueryAsync<int>(
                    RerunRunSql.InsertFailedSubsetExecutions,
                    new
                    {
                        org_id = parent.OrgId,
                        parent_run_id = parent.Id,
                        new_run_id = runId,
                        source_evidence_revision_id = sourceEvidenceRevisionId!.Value,
                    },
                    token)
                .ConfigureAwait(false);
            if (shardIndexes.Count == 0)
            {
                return Result.Failure<IReadOnlyList<int>>(OrchestratorErrors.RerunScopeEmpty);
            }

            return Result.Success<IReadOnlyList<int>>([.. shardIndexes]);
        }

        var written = await writer
            .WriteAsync(run, WriteExecutionsAsync, afterSlots: null, cancellationToken)
            .ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return Result.Failure<RunRerunCreated>(written.Error!);
        }

        activity?.SetTag("evidgate.run_id", runId.ToString("D"));
        activity?.SetTag("evidgate.run.rerun_scope", rerunScope);

        return Result.Success(
            new RunRerunCreated(runId, parent.Id, rerunScope, "queued", parent.UnverifiedRef, captureConfig),
            201);
    }

    private static Dictionary<string, string> BuildAuditMetadata(
        Guid parentRunId,
        string rerunScope,
        Guid? sourceEvidenceRevisionId)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["parent_run_id"] = parentRunId.ToString("D"),
            ["rerun_scope"] = rerunScope,
        };
        if (sourceEvidenceRevisionId is { } revisionId)
        {
            metadata["source_evidence_revision_id"] = revisionId.ToString("D");
        }

        return metadata;
    }

    /// <summary>The rerun body: only <c>rerun_scope</c>, one of <c>full</c> or <c>failed_subset</c>.</summary>
    private static Result<string> ParseScope(ReadOnlyMemory<byte> body)
    {
        if (body.IsEmpty)
        {
            return Result.Failure<string>(InvalidScope("rerun_scope is required", "/rerun_scope", "required"));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return Result.Failure<string>(Error.Invalid(
                "the request body is not JSON",
                [new ErrorDetail(string.Empty, ApiErrorCode.RequestInvalid)]));
        }

        using var parsed = document;
        var root = parsed.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Result.Failure<string>(Error.Invalid(
                "the request body must be a JSON object",
                [new ErrorDetail(string.Empty, ApiErrorCode.RequestInvalid)]));
        }

        if (UnstorableJsonText.HasUnstorableText(root))
        {
            return Result.Failure<string>(InvalidScope("the request body carries text that cannot be stored", string.Empty, InvalidValue));
        }

        foreach (var member in root.EnumerateObject())
        {
            if (!string.Equals(member.Name, ScopeMember, StringComparison.Ordinal))
            {
                return Result.Failure<string>(InvalidScope("the request body carries an unknown field", "/rerun_scope", "additional_properties"));
            }
        }

        if (!root.TryGetProperty(ScopeMember, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return Result.Failure<string>(InvalidScope("rerun_scope is required", "/rerun_scope", "required"));
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return Result.Failure<string>(InvalidScope("rerun_scope must be full or failed_subset", "/rerun_scope", InvalidValue));
        }

        var scope = element.GetString()!;
        if (scope is not ("full" or "failed_subset"))
        {
            return Result.Failure<string>(InvalidScope("rerun_scope must be full or failed_subset", "/rerun_scope", InvalidValue));
        }

        return Result.Success(scope);
    }

    private static Error InvalidScope(string message, string path, string reason) =>
        OrchestratorErrors.InvalidScope(message, [new ErrorDetail(path, reason)]);
}
