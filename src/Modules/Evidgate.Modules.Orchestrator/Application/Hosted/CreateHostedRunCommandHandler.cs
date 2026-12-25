using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.JobSpecs;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>
/// The handler of <see cref="CreateHostedRunCommand"/>: every refusal is decided before the first write, and the
/// request, run, job document and job commit together on the caller's tenant transaction or not at all.
/// </summary>
[AuditedAction("hosted_run.create")]
[Permission(Permissions.HostedRun.Create)]
internal sealed class CreateHostedRunCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IOptions<HostedRunOptions> options,
    Lazy<ContractSchemaSet> schemas,
    RunPreparation preparation,
    RunWriter writer,
    IRunScriptPins runPins,
    IProducerRegistry producers,
    JobSpecWriter documents,
    IOutboxWriter outbox,
    IAuditTrail audit)
    : ICommandHandler<CreateHostedRunCommand, Result<HostedRunCreated>>
{
    /// <summary>The one shard of a hosted run, the manifest's <c>shard-1</c>.</summary>
    private const string Shard = "shard-1";

    /// <inheritdoc />
    public async ValueTask<Result<HostedRunCreated>> Handle(CreateHostedRunCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(CreateHostedRunCommand));

        if (OrchestratorScope.Project(command.ProjectId, principals, tenant) is { } mismatch)
        {
            return Result.Failure<HostedRunCreated>(mismatch);
        }

        // A project of another tenant is not found whether or not this deployment admits hosted runs.
        var project = await db.QuerySingleOrDefaultAsync<Guid?>(
            HostedOriginSql.ProjectExists,
            new { org_id = scopes.Require().OrgId, project_id = command.ProjectId },
            cancellationToken).ConfigureAwait(false);
        if (project is null)
        {
            return Result.Failure<HostedRunCreated>(OrchestratorErrors.ProjectNotFound);
        }

        // Admission: whether a hosted run may be asked for at all is decided here, before the body is read. Usage
        // limits and execution slots are to be asked at this same place.
        var settings = options.Value;
        if (!settings.AdmissionEnabled)
        {
            return Result.Failure<HostedRunCreated>(HostedRunErrors.AdmissionDisabled);
        }

        if (string.IsNullOrEmpty(settings.RunnerImageDigest))
        {
            return Result.Failure<HostedRunCreated>(HostedRunErrors.ImageMissing);
        }

        var body = HostedRunBody.Parse(command.Body, schemas.Value);
        if (!body.IsSuccess)
        {
            return Result.Failure<HostedRunCreated>(body.Error!);
        }

        var plan = await PlanAsync(command.ProjectId, body.Value, cancellationToken).ConfigureAwait(false);
        return plan.IsSuccess
            ? await WriteAsync(command.ProjectId, body.Value, plan.Value, settings, cancellationToken).ConfigureAwait(false)
            : Result.Failure<HostedRunCreated>(plan.Error!);
    }

    /// <summary>Every database answer a refusal can come from, read before anything is written.</summary>
    private async ValueTask<Result<HostedRunPlan>> PlanAsync(Guid projectId, HostedRunBody body, CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;

        var approved = await ApprovedScriptAsync(projectId, body, cancellationToken).ConfigureAwait(false);
        if (!approved.IsSuccess)
        {
            return Refused(approved.Error!);
        }

        var origins = (await db.QueryAsync<OriginRow>(
            HostedOriginSql.ListLive,
            new { org_id = orgId, project_id = projectId },
            cancellationToken).ConfigureAwait(false)).ToList();
        if (origins.Find(origin => origin.Id == body.OriginId) is not { } start)
        {
            return Refused(HostedRunErrors.OriginUnknown);
        }

        var (releaseId, releaseError) = await RunReleaseBinding
            .ResolveAsync(body.ReleaseId, projectId, orgId, db, cancellationToken)
            .ConfigureAwait(false);
        if (releaseError is not null)
        {
            return Refused(releaseError);
        }

        var prepared = await preparation.FromManifestAsync(orgId, projectId, body.ManifestId, cancellationToken)
            .ConfigureAwait(false);
        if (!prepared.IsSuccess)
        {
            return Refused(prepared.Error!);
        }

        var pinned = prepared.Value;
        var script = approved.Value;
        var digests = AgentRunJobs.BuildDigests(body.Components.GetRawText());
        if (PinRefusal(pinned, script.TestCaseId!.Value, digests.Count) is { } refusal)
        {
            return Refused(refusal);
        }

        return Result.Success(new HostedRunPlan(
            script,
            [.. origins.Select(origin => origin.Render())],
            start.Render(),
            releaseId,
            pinned,
            digests.First()));

        static Result<HostedRunPlan> Refused(Error error) => Result.Failure<HostedRunPlan>(error);
    }

    /// <summary>The approved, current revision of this project that the body names by id and hash.</summary>
    private async ValueTask<Result<PinnedScriptRevision>> ApprovedScriptAsync(
        Guid projectId,
        HostedRunBody body,
        CancellationToken cancellationToken)
    {
        var script = await runPins.LockRevisionAsync(projectId, body.ScriptRevisionId, cancellationToken).ConfigureAwait(false);
        if (script is null)
        {
            return Result.Failure<PinnedScriptRevision>(HostedRunErrors.RevisionNotApproved);
        }

        if (!string.Equals(script.ContentHash, body.ContentHash, StringComparison.Ordinal))
        {
            return Result.Failure<PinnedScriptRevision>(HostedRunErrors.RevisionHashMismatch);
        }

        if (script.Retired)
        {
            return Result.Failure<PinnedScriptRevision>(HostedRunErrors.RevisionRetired);
        }

        return script.TestCaseId is null
            ? Result.Failure<PinnedScriptRevision>(HostedRunErrors.RevisionWithoutCase)
            : Result.Success(script);
    }

    /// <summary>Why the manifest and build pins cannot be run by one hosted job, or nothing.</summary>
    private static Error? PinRefusal(PreparedRun pinned, Guid testCaseId, int buildDigests)
    {
        // One job runs the script once, so a second variant or target of the same case could never report.
        if (pinned.Planned.ExecutionCount != 1
            || pinned.Planned.ShardCount != 1
            || pinned.Planned.CaseIds.Count != 1
            || !pinned.Planned.CaseIds.Contains(testCaseId))
        {
            return HostedRunErrors.PlanMismatch;
        }

        if (buildDigests != 1)
        {
            return buildDigests == 0 ? HostedRunErrors.BuildRequired : HostedRunErrors.BuildAmbiguous(buildDigests);
        }

        return TimeSpan.FromSeconds(HostedJobLimits.ExecutionSeconds) > pinned.CollectionTimeout
            ? HostedRunErrors.TimeoutTooLong
            : null;
    }

    private async ValueTask<Result<HostedRunCreated>> WriteAsync(
        Guid projectId,
        HostedRunBody body,
        HostedRunPlan plan,
        HostedRunOptions settings,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var runId = Guid.CreateVersion7();
        var requestId = Guid.CreateVersion7();
        var pinned = plan.Prepared;
        var capture = await preparation.CaptureConfigAsync(orgId, projectId, runId, cancellationToken)
            .ConfigureAwait(false);
        if (!capture.IsSuccess)
        {
            return Result.Failure<HostedRunCreated>(capture.Error!);
        }

        // test_commit is the content hash: what this run tests the application with is that exact revision, and
        // script stability compares runs by it.
        var run = new NewRun(
            runId, orgId, projectId, body.ManifestId, pinned.PolicyRevisionId, pinned.SuiteRevisionId,
            pinned.EnvironmentRevisionId, body.Components.GetRawText(), pinned.CollectionTimeout, pinned.LateWindowMinutes,
            RunIdentityRules.Resolve(null), capture.Value,
            AuditMetadata: new Dictionary<string, string>
            {
                ["revision_id"] = body.ScriptRevisionId.ToString("D"),
                ["origin_id"] = body.OriginId.ToString("D"),
            },
            Origin: HostedRun.Origin,
            TestCommit: plan.Script.ContentHash);

        var written = await writer.WriteAsync(
            run,
            token => preparation.WritePlannedExecutionsAsync(orgId, runId, pinned.Planned, token),
            token => QueueAsync(requestId, run, body, plan, settings, token),
            cancellationToken).ConfigureAwait(false);

        return written.IsSuccess
            ? Result.Success(new HostedRunCreated(requestId, runId, HostedRun.Queued), 201)
            : Result.Failure<HostedRunCreated>(written.Error!);
    }

    /// <summary>The writes that follow the run row and its slot: pin, release binding, document, request and job.</summary>
    private async ValueTask<Result> QueueAsync(
        Guid requestId,
        NewRun run,
        HostedRunBody body,
        HostedRunPlan plan,
        HostedRunOptions settings,
        CancellationToken cancellationToken)
    {
        await runPins.PinAsync(
            run.ProjectId,
            run.Id,
            [new ScriptRevisionPin(plan.Script.ScriptId, plan.Script.ContentHash)],
            cancellationToken).ConfigureAwait(false);

        if (plan.ReleaseId is { } releaseId)
        {
            await RunReleaseBinding.BindAsync(
                releaseId, run.ProjectId, run.Id, run.OrgId, body.Components, db, outbox, audit,
                AuditActorResolver.From(principals.Current), cancellationToken).ConfigureAwait(false);
        }

        // The hosted job owns the run's one producer slot from the start, so no customer credential can report
        // results into a run Evidgate executes itself.
        var jobId = Guid.CreateVersion7();
        var slot = await producers.BindOrCheckAsync(run.Id, Shard, HostedRun.ProducerOwner(jobId), cancellationToken)
            .ConfigureAwait(false);
        if (!slot.IsSuccess)
        {
            return Result.Failure(slot.Error!);
        }

        var document = await documents
            .WriteHostedAsync(run.Id, Document(run, body, plan, settings), cancellationToken)
            .ConfigureAwait(false);
        if (!document.IsSuccess)
        {
            return Result.Failure(document.Error!);
        }

        await InsertRequestAndJobAsync(requestId, jobId, document.Value, run, body, plan, settings, cancellationToken)
            .ConfigureAwait(false);

        return Result.Success();
    }

    private async ValueTask InsertRequestAndJobAsync(
        Guid requestId,
        Guid jobId,
        string jobSpecHash,
        NewRun run,
        HostedRunBody body,
        HostedRunPlan plan,
        HostedRunOptions settings,
        CancellationToken cancellationToken)
    {
        await db.ExecuteAsync(
            HostedRunSql.InsertRequest,
            new
            {
                id = requestId,
                org_id = run.OrgId,
                project_id = run.ProjectId,
                run_id = run.Id,
                script_revision_id = body.ScriptRevisionId,
                script_id = plan.Script.ScriptId,
                content_hash = plan.Script.ContentHash,
                origin_id = body.OriginId,
            },
            cancellationToken).ConfigureAwait(false);

        await db.ExecuteAsync(
            HostedRunSql.InsertJob,
            new
            {
                id = jobId,
                org_id = run.OrgId,
                run_id = run.Id,
                job_spec_hash = jobSpecHash,
                run_namespace = JobSpec.NamespaceOf(run.Id),
                queue_timeout_s = settings.QueueTimeoutSeconds,
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static HostedJobSpec Document(NewRun run, HostedRunBody body, HostedRunPlan plan, HostedRunOptions settings) => new(
        HostedJobSpec.Version,
        JobSpec.NamespaceOf(run.Id),
        SideEffecting: true,
        new HostedJobSource(HostedJobSpec.ScriptRevisionSource, body.ScriptRevisionId, plan.Script.ContentHash),
        plan.AllowedOrigins,
        plan.StartOrigin,
        run.SuiteRevisionId,
        run.EnvironmentRevisionId,
        plan.AppDigest,
        settings.RunnerImageDigest!,
        settings.QueueTimeoutSeconds,
        HostedJobLimits.ExecutionSeconds,
        HostedJobLimits.Fixed);

    /// <summary>What the refusals already decided, carried to the writes.</summary>
    private sealed record HostedRunPlan(
        PinnedScriptRevision Script,
        IReadOnlyList<string> AllowedOrigins,
        string StartOrigin,
        Guid? ReleaseId,
        PreparedRun Prepared,
        string AppDigest);

    /// <summary>One live origin of the project.</summary>
    private sealed class OriginRow
    {
        public Guid Id { get; set; }

        public string Host { get; set; } = string.Empty;

        public int Port { get; set; }

        public string Render() => new HostedOrigin(Host, Port).Render();
    }
}
