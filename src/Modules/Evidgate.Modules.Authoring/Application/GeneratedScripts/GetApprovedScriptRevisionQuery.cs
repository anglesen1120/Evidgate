using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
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
[Permission(Permissions.Authoring.Read)]
internal sealed class GetApprovedScriptRevisionQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetApprovedScriptRevisionQuery, Result<ApprovedScriptRevisionDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ApprovedScriptRevisionDto>> Handle(
        GetApprovedScriptRevisionQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetApprovedScriptRevisionQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ApprovedScriptRevisionDto>(scopeError);
        }

        // No separate project probe: a missing project answers the same 404 as a missing revision.
        var row = await db.QuerySingleOrDefaultAsync<ApprovedRevisionContentRow>(
            ScriptRevisionSql.ApprovedRevisionContent,
            new { org_id = scopes.Require().OrgId, project_id = query.ProjectId, script_id = query.ScriptId },
            cancellationToken).ConfigureAwait(false);

        return row is null
            ? Result.Failure<ApprovedScriptRevisionDto>(Error.NotFound("the script has no approved revision in this project"))
            : Result.Success(new ApprovedScriptRevisionDto(row.ContentHash, row.ApprovedAt, row.Content));
    }
}
