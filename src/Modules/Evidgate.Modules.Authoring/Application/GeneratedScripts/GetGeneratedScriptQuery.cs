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

/// <summary>One generated script with its step bindings; the content is never returned.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script.</param>
internal sealed record GetGeneratedScriptQuery(Guid ProjectId, Guid ScriptId) : IQuery<Result<GeneratedScriptDetailDto>>;

/// <summary>Handler of <see cref="GetGeneratedScriptQuery"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="stability">The stability read of the script.</param>
[Permission(Permissions.Authoring.Read)]
internal sealed class GetGeneratedScriptQueryHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ScriptStabilityEvaluator stability) : IQueryHandler<GetGeneratedScriptQuery, Result<GeneratedScriptDetailDto>>
{
    private static readonly ScriptPreActionCheckDto BoundCheck = new(true, true, true, true);

    /// <inheritdoc />
    public async ValueTask<Result<GeneratedScriptDetailDto>> Handle(
        GetGeneratedScriptQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(GetGeneratedScriptQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<GeneratedScriptDetailDto>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = query.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<GeneratedScriptDetailDto>(AuthoringRules.ProjectNotFound);
        }

        var row = await db.QuerySingleOrDefaultAsync<GeneratedScriptRow>(
            GeneratedScriptSql.ScriptRow,
            new { org_id = orgId, project_id = query.ProjectId, script_id = query.ScriptId },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return Result.Failure<GeneratedScriptDetailDto>(Error.NotFound("the generated script does not exist in this project"));
        }

        var steps = await db.QueryAsync<GeneratedScriptStepRow>(
            GeneratedScriptSql.ScriptSteps,
            new { org_id = orgId, project_id = query.ProjectId, script_id = query.ScriptId },
            cancellationToken).ConfigureAwait(false);
        var runs = await stability.DetailAsync(query.ScriptId, cancellationToken).ConfigureAwait(false);

        return Result.Success(new GeneratedScriptDetailDto(
            row.ScriptId,
            new GeneratedScriptCaseRefDto(row.ManualTestCaseId, row.Code, row.ManualCaseVersionNo),
            row.TestCaseId,
            row.EnvironmentName,
            row.State,
            row.Version,
            row.ContentHash,
            row.LintState,
            [.. steps.Select(ToStep)],
            row.CreatedAt,
            ToRevision(row),
            runs,
            row.ActivatedAt,
            row.RetiredAt,
            row.RetireReason));
    }

    private static ScriptRevisionSummaryDto ToRevision(GeneratedScriptRow row) =>
        row.RevisionId is not null
            ? new ScriptRevisionSummaryDto("approved", row.RevisionContentHash, row.RevisionApprovedAt, row.RevisionLintState)
            : new ScriptRevisionSummaryDto("none", null, null, null);

    private static ScriptStepBindingDto ToStep(GeneratedScriptStepRow row)
    {
        var locator = row.LocatorStrategy is { } strategy && row.LocatorValue is { } value
            ? new ScriptLocatorDto(strategy, value, row.LocatorName)
            : null;
        var check = string.Equals(row.BindingState, "bound", StringComparison.Ordinal) && row.HasCheck ? BoundCheck : null;

        return new ScriptStepBindingDto(row.StepNo, row.BindingState, row.Reason, row.BindingSource, locator, check);
    }
}
