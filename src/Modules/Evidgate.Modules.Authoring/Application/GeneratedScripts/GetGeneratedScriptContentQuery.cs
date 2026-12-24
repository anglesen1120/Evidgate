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

/// <summary>One generated script's stored text for a reviewer; the answer is never cached.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script.</param>
internal sealed record GetGeneratedScriptContentQuery(Guid ProjectId, Guid ScriptId) : IQuery<Result<GeneratedScriptContentDto>>;

/// <summary>Handler of <see cref="GetGeneratedScriptContentQuery"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetGeneratedScriptContentQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetGeneratedScriptContentQuery, Result<GeneratedScriptContentDto>>
{
    /// <inheritdoc />
    public async ValueTask<Result<GeneratedScriptContentDto>> Handle(
        GetGeneratedScriptContentQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetGeneratedScriptContentQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<GeneratedScriptContentDto>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<GeneratedScriptContentDto>(AuthoringRules.ProjectNotFound);
        }

        var row = await db.QuerySingleOrDefaultAsync<ScriptApprovalRow>(
            ScriptRevisionSql.ScriptContent,
            new { org_id = orgId, project_id = query.ProjectId, script_id = query.ScriptId },
            cancellationToken).ConfigureAwait(false);

        return row is null
            ? Result.Failure<GeneratedScriptContentDto>(Error.NotFound("the generated script does not exist in this project"))
            : Result.Success(new GeneratedScriptContentDto(row.ScriptId, row.ContentHash, row.Content) { Version = row.Version });
    }
}
