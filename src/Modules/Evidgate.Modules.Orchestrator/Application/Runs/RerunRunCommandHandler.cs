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
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Application.Runs;

/// <summary>
/// Handler of <see cref="RerunRunCommand"/>: locks the parent run, reuses its pinned manifest, suite, environment and
/// policy, and writes a new run with its planned executions, producer slots and audit entry in the same tenant
/// transaction. The capture document is built from the current options, so a redaction rule added after the parent
/// also covers the rerun. A full rerun derives the whole manifest; a failed-subset rerun selects on the server the
/// parent's latest-attempt failed, timed_out, error or blocked planned executions in one set-based insert.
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
    ICaptureOptionsReader captureOptionsReader,
    Lazy<ContractSchemaSet> schemas,
    IOptions<IngestionLimits> ingestionLimits,
    IRunScriptPins runPins,
    AgentRunJobs agentJobs)
    : ICommandHandler<RerunRunCommand, Result<RunRerunOutcome>>
{
    private const string ScopeMember = "rerun_scope";
    private const string InvalidValue = "invalid_value";

    /// <inheritdoc />
    public async ValueTask<Result<RunRerunOutcome>> Handle(RerunRunCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(RerunRunCommand));

        var parsedScope = ParseScope(command.Body);
        if (!parsedScope.IsSuccess)
        {
            return Result.Failure<RunRerunOutcome>(parsedScope.Error!);
        }

        var scope = scopes.Require();
        var parent = await db.QuerySingleOrDefaultAsync<ParentRunRow>(
                RerunRunSql.LockParentRun,
                new { run_id = command.ParentRunId, org_id = scope.OrgId },
                cancellationToken)
            .ConfigureAwait(false);
        if (parent is null || OrchestratorScope.Project(parent.ProjectId, principals, tenant) is not null)
        {
            return Result.Failure<RunRerunOutcome>(OrchestratorErrors.RunNotFound);
        }

        // Copied into an ordinary run it would carry the hosted origin with no request and no runner job.
        if (parent.Origin == HostedRun.Origin)
        {
            return Result.Failure<RunRerunOutcome>(HostedRunErrors.RerunUnsupported);
        }

        var rerunScope = parsedScope.Value;
        var isAgentRun = parent.AgentPoolId is not null;
        if (isAgentRun && rerunScope == "failed_subset")
        {
            return Result.Failure<RunRerunOutcome>(AgentRunErrors.RerunScope);
        }

        if (rerunScope == "failed_subset" && parent.CurrentEvidenceRevisionId is null)
        {
            return Result.Failure<RunRerunOutcome>(OrchestratorErrors.NoSourceRevision);
        }

        PlannedSet? planned = null;
        if (rerunScope == "full")
        {
            var derived = await DeriveWholeManifestAsync(parent, cancellationToken).ConfigureAwait(false);
            if (!derived.IsSuccess)
            {
                return Result.Failure<RunRerunOutcome>(derived.Error!);
            }

            planned = derived.Value;
        }

        AgentRunPlan? agentPlan = null;
        if (isAgentRun)
        {
            var resolved = await ResolveAgentAsync(parent, planned!.ShardCount, cancellationToken).ConfigureAwait(false);
            if (!resolved.IsSuccess)
            {
                return Result.Failure<RunRerunOutcome>(resolved.Error!);
            }

            agentPlan = resolved.Value;
        }

        var runId = Guid.CreateVersion7();
        var captureOptions = await captureOptionsReader.GetAsync(parent.OrgId, parent.ProjectId, cancellationToken)
            .ConfigureAwait(false);
        var captureConfig = RunCaptureConfig.Build(runId, parent.ProjectId, captureOptions, schemas.Value);
        if (!captureConfig.IsSuccess)
        {
            return Result.Failure<RunRerunOutcome>(captureConfig.Error!);
        }

        var newRun = BuildRun(parent, runId, rerunScope, captureConfig.Value);
        if (agentPlan is not null)
        {
            newRun = newRun with { Origin = "ci" };
        }

        var written = await writer
            .WriteAsync(
                newRun,
                token => planned is null
                    ? InsertFailedSubsetAsync(parent, runId, token)
                    : InsertPlannedAsync(parent.OrgId, runId, planned, token),
                afterSlots: token => CarryOverAsync(parent, runId, agentPlan, token),
                cancellationToken)
            .ConfigureAwait(false);
        if (!written.IsSuccess)
        {
            return Result.Failure<RunRerunOutcome>(written.Error!);
        }

        activity?.SetTag("evidgate.run_id", runId.ToString("D"));
        activity?.SetTag("evidgate.run.rerun_scope", rerunScope);

        return Result.Success(
            new RunRerunOutcome(runId, parent.Id, rerunScope, "queued", parent.UnverifiedRef, captureConfig.Value),
            201);
    }

    private async ValueTask<Result<PlannedSet>> DeriveWholeManifestAsync(
        ParentRunRow parent,
        CancellationToken cancellationToken)
    {
        var document = await db.QuerySingleOrDefaultAsync<string>(
                RerunRunSql.ManifestDocument,
                new { org_id = parent.OrgId, project_id = parent.ProjectId, manifest_id = parent.ManifestId },
                cancellationToken)
            .ConfigureAwait(false);
        if (document is null)
        {
            return Result.Failure<PlannedSet>(OrchestratorErrors.ManifestNotFound);
        }

        var (derived, refusal) = await RunPlanDeriver
            .DeriveAsync(catalog, parent.ProjectId, document, ingestionLimits.Value, cancellationToken)
            .ConfigureAwait(false);
        return derived is null ? Result.Failure<PlannedSet>(refusal!) : Result.Success(derived);
    }

    /// <summary>The parent's pool judged again: it, its profile or the run's limits may have changed since.</summary>
    private ValueTask<Result<AgentRunPlan>> ResolveAgentAsync(
        ParentRunRow parent, int shardCount, CancellationToken cancellationToken) =>
        agentJobs.ResolveByPoolIdAsync(
            parent.OrgId,
            parent.ProjectId,
            parent.AgentPoolId!.Value,
            new AgentRunRunFacts(
                parent.IsFork,
                parent.HeadSha,
                parent.Components,
                TimeSpan.FromTicks(parent.CollectionTimeoutMicroseconds * 10),
                shardCount),
            cancellationToken);

    /// <summary>What the new run takes from its parent besides its cases: the script pins and, for agents, a job.</summary>
    private async ValueTask<Result> CarryOverAsync(
        ParentRunRow parent, Guid runId, AgentRunPlan? agentPlan, CancellationToken cancellationToken)
    {
        await runPins.CopyAsync(parent.ProjectId, parent.Id, runId, cancellationToken).ConfigureAwait(false);
        return agentPlan is null
            ? Result.Success()
            : await agentJobs
                .EnqueueAsync(
                    parent.OrgId,
                    runId,
                    parent.SuiteRevisionId,
                    parent.EnvironmentRevisionId,
                    agentPlan,
                    cancellationToken)
                .ConfigureAwait(false);
    }

    private static NewRun BuildRun(ParentRunRow parent, Guid runId, string rerunScope, string captureConfig) =>
        new(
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
            new RunIdentity(
                parent.RefKind,
                parent.RefName,
                parent.PrNumber,
                parent.HeadSha,
                parent.BaseSha,
                parent.TriggerEvent,
                parent.IsFork,
                parent.UnverifiedRef),
            captureConfig,
            parent.Id,
            rerunScope,
            parent.CurrentEvidenceRevisionId,
            BuildAuditMetadata(parent.Id, rerunScope, parent.CurrentEvidenceRevisionId),
            parent.Origin);

    private async ValueTask<Result<IReadOnlyList<int>>> InsertPlannedAsync(
        Guid orgId,
        Guid runId,
        PlannedSet planned,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            OrchestratorSql.InsertPlannedExecutions,
            new { org_id = orgId, run_id = runId, rows = planned.RowsJson },
            cancellationToken).ConfigureAwait(false);
        return Result.Success<IReadOnlyList<int>>(Enumerable.Range(1, planned.ShardCount).ToArray());
    }

    /// <summary>The caller refused a parent with no current revision before this runs.</summary>
    private async ValueTask<Result<IReadOnlyList<int>>> InsertFailedSubsetAsync(
        ParentRunRow parent,
        Guid runId,
        CancellationToken cancellationToken)
    {
        var shardIndexes = await db.QueryAsync<int>(
                RerunRunSql.InsertFailedSubsetExecutions,
                new
                {
                    org_id = parent.OrgId,
                    parent_run_id = parent.Id,
                    new_run_id = runId,
                    source_evidence_revision_id = parent.CurrentEvidenceRevisionId!.Value,
                },
                cancellationToken)
            .ConfigureAwait(false);
        return shardIndexes.Count == 0
            ? Result.Failure<IReadOnlyList<int>>(OrchestratorErrors.RerunScopeEmpty)
            : Result.Success<IReadOnlyList<int>>([.. shardIndexes]);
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
