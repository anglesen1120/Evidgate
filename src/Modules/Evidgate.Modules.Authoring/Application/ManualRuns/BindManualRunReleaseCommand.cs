using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>Binds a manual run to an active release (<c>POST /v1/manual-runs/{r}/release</c>).</summary>
/// <param name="RunId">The run from the route.</param>
/// <param name="Body">The strict JSON object the route read; the handler validates its members.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record BindManualRunReleaseCommand(Guid RunId, JsonElement Body, string IdempotencyKey)
    : ICommand<Result<ManualRunReleaseDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="BindManualRunReleaseCommand"/>: an open run is pointed at an active release of its project.
/// The run row is locked before its state is read, so a concurrent close either wins (this bind is refused
/// <c>manual_run_closed</c>) or waits (this bind lands first). Binding again while open replaces the release.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's own tenant context, whose project must be the run's when set.</param>
/// <param name="releases">The release eligibility read, without which the run would not know a draft.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.manual_run.release.bind")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class BindManualRunReleaseCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IReleaseTargetReader releases,
    IAuditTrail audit) : ICommandHandler<BindManualRunReleaseCommand, Result<ManualRunReleaseDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ManualRunReleaseDto>> Handle(
        BindManualRunReleaseCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(BindManualRunReleaseCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (ManualCaseBody.RequiredId(command.Body, "release_id", out var releaseId) is { } invalid)
        {
            return Result.Failure<ManualRunReleaseDto>(invalid);
        }

        var orgId = scopes.Require().OrgId;
        var locked = await db.QuerySingleOrDefaultAsync<ManualRunLockRow>(
            ManualRunLockSql.LockRun,
            new { run_id = command.RunId, org_id = orgId },
            cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return Result.Failure<ManualRunReleaseDto>(ManualRunErrors.NotFound);
        }

        if (AuthoringRules.Project(locked.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualRunReleaseDto>(scopeError);
        }

        if (locked.State != ManualRunStates.Open)
        {
            return Result.Failure<ManualRunReleaseDto>(ManualRunErrors.Closed);
        }

        var target = await releases.FindAsync(releaseId, locked.ProjectId, cancellationToken).ConfigureAwait(false);
        if (target == ReleaseTarget.NotFound)
        {
            return Result.Failure<ManualRunReleaseDto>(ManualRunErrors.NotFound);
        }

        if (target == ReleaseTarget.Draft)
        {
            return Result.Failure<ManualRunReleaseDto>(ManualRunErrors.ReleaseNotActive);
        }

        await db.ExecuteAsync(
            ManualResultSql.BindRelease,
            new { org_id = orgId, run_id = command.RunId, release_id = releaseId },
            cancellationToken).ConfigureAwait(false);

        audit.Describe(new AuditObject(
            "manual_run",
            command.RunId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["run_id"] = command.RunId.ToString("D"),
                ["release_id"] = releaseId.ToString("D"),
            },
            ProjectId: locked.ProjectId));

        return Result.Success(new ManualRunReleaseDto(command.RunId, releaseId));
    }
}
