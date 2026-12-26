using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>The approved revision of one generated script for a run that executes it; the answer is never cached.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script.</param>
internal sealed record GetApprovedScriptRevisionQuery(Guid ProjectId, Guid ScriptId) : IQuery<Result<ApprovedScriptRevisionDto>>;

/// <summary>Handler of <see cref="GetApprovedScriptRevisionQuery"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="jobs">The leases, which decide whether a hosted job token may still read.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetApprovedScriptRevisionQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAgentJobAccess jobs) : IQueryHandler<GetApprovedScriptRevisionQuery, Result<ApprovedScriptRevisionDto>>
{
    private static Error NoRevision { get; } = Error.NotFound("the script has no approved revision in this project");

    /// <inheritdoc />
    public async ValueTask<Result<ApprovedScriptRevisionDto>> Handle(
        GetApprovedScriptRevisionQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetApprovedScriptRevisionQuery));

        ArgumentNullException.ThrowIfNull(query);

        var hosted = principals.Current is { Kind: PrincipalKind.HostedJob };
        var holder = hosted ? JobHolder.From(principals.Current) : null;
        if (hosted && await HostedRefusalAsync(holder, query, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<ApprovedScriptRevisionDto>(refusal);
        }

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ApprovedScriptRevisionDto>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ApprovedScriptRevisionDto>(AuthoringRules.ProjectNotFound);
        }

        var row = await db.QuerySingleOrDefaultAsync<ApprovedRevisionContentRow>(
            ScriptRevisionSql.ApprovedRevisionContent,
            new { org_id = orgId, project_id = query.ProjectId, script_id = query.ScriptId },
            cancellationToken).ConfigureAwait(false);

        // A hosted job reads the revision its run was pinned to and no other.
        return row is null
            || (holder?.Hosted is { } pinned && !string.Equals(row.ContentHash, pinned.ContentHash, StringComparison.Ordinal))
                ? Result.Failure<ApprovedScriptRevisionDto>(NoRevision)
                : Result.Success(new ApprovedScriptRevisionDto(row.ContentHash, row.ApprovedAt, row.Content));
    }

    private async ValueTask<Error?> HostedRefusalAsync(
        JobHolder? holder,
        GetApprovedScriptRevisionQuery query,
        CancellationToken cancellationToken)
    {
        if (holder?.Hosted is not { } bound
            || query.ProjectId != bound.ProjectId
            || query.ScriptId != bound.ScriptId)
        {
            return NoRevision;
        }

        var job = await jobs.FindByIdAsync(holder, bound.RunId, bound.JobId, cancellationToken).ConfigureAwait(false);

        return job switch
        {
            null => NoRevision,
            { LiveEpoch: null } => AgentJobErrors.StaleLease,
            _ => null,
        };
    }
}
