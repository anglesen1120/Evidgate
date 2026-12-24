using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.Testability;

/// <summary>One project's newest testability measurement; the read never computes a score.</summary>
/// <param name="ProjectId">The project from the route.</param>
internal sealed record GetProjectTestabilityQuery(Guid ProjectId) : IQuery<Result<ProjectTestabilityDto>>;

/// <summary>Handler of <see cref="GetProjectTestabilityQuery"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetProjectTestabilityQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetProjectTestabilityQuery, Result<ProjectTestabilityDto>>
{
    private static readonly TestabilityEvidenceCountsDto NoCounts = new(0, 0, 0, 0, 0);

    /// <inheritdoc />
    public async ValueTask<Result<ProjectTestabilityDto>> Handle(
        GetProjectTestabilityQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetProjectTestabilityQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ProjectTestabilityDto>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ProjectTestabilityDto>(AuthoringRules.ProjectNotFound);
        }

        var row = await TestabilityStore.NewestAsync(db, orgId, query.ProjectId, cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Success(new ProjectTestabilityDto(
                null,
                null,
                TestabilityFormula.FormulaVersion,
                NoCounts,
                TestabilityFormula.NoEvidence));
        }

        return Result.Success(new ProjectTestabilityDto(
            row.Score,
            row.MeasuredAt,
            row.FormulaVersion,
            new TestabilityEvidenceCountsDto(
                row.Bound, row.NotApplicable, row.Unbound, row.Cases, row.CasesWithoutElementSteps),
            row.UnavailableReason));
    }
}
