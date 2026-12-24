using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>The outcome summary of one run (<c>GET /v1/manual-runs/{r}/summary</c>).</summary>
/// <param name="RunId">The run from the route.</param>
internal sealed record GetManualRunSummaryQuery(Guid RunId) : IQuery<Result<ManualRunOutcomeSummaryDto>>;

/// <summary>
/// Handler of <see cref="GetManualRunSummaryQuery"/>: counts over the run's own latest results, so an open run shows
/// its summary while it never enters coverage or a report. A run of another tenant answers 404 like a missing one; a
/// credential narrowed to a sibling project is refused.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetManualRunSummaryQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant) : IQueryHandler<GetManualRunSummaryQuery, Result<ManualRunOutcomeSummaryDto>>
{
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <inheritdoc />
    public async ValueTask<Result<ManualRunOutcomeSummaryDto>> Handle(
        GetManualRunSummaryQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetManualRunSummaryQuery));

        ArgumentNullException.ThrowIfNull(query);

        var orgId = scopes.Require().OrgId;
        var run = await db.QuerySingleOrDefaultAsync<ManualOutcomeRunRow>(
            ManualOutcomeSql.RunHeader,
            new { org_id = orgId, id = query.RunId },
            cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return Result.Failure<ManualRunOutcomeSummaryDto>(ManualRunErrors.NotFound);
        }

        if (AuthoringRules.Project(run.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ManualRunOutcomeSummaryDto>(scopeError);
        }

        var row = await db.QuerySingleOrDefaultAsync<ManualOutcomeSummaryRow>(
            ManualOutcomeSql.RunSummary,
            new { org_id = orgId, project_id = run.ProjectId, manual_run_id = run.Id },
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("the run summary read returned no row");

        return Result.Success(new ManualRunOutcomeSummaryDto(
            run.Id,
            run.State,
            JsonSerializer.Deserialize<ManualOutcomeCountsDto>(row.Counts, Wire) ?? new ManualOutcomeCountsDto(0, 0, 0, 0, 0, 0),
            JsonSerializer.Deserialize<List<ManualOutcomeFeatureDto>>(row.Features, Wire) ?? [],
            JsonSerializer.Deserialize<List<ManualOutcomeRequirementDto>>(row.Requirements, Wire) ?? []));
    }
}
