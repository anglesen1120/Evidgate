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
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// Resolves the approved case and environment a generation session starts from. A command although it only
/// reads: it writes one audit row, and only a command's unit of work may describe one.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The parsed request body, judged against <c>script-generation-context.v1</c>.</param>
internal sealed record ResolveScriptGenerationContextCommand(Guid ProjectId, JsonElement Body)
    : ICommand<Result<ScriptGenerationContextResponse>>;

/// <summary>Handler of <see cref="ResolveScriptGenerationContextCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, for the project scope check.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="catalog">Answers which linked catalog cases are archived.</param>
/// <param name="environments">Reads the environment's current revision.</param>
/// <param name="caps">The exploration caps in force.</param>
/// <param name="captureOptions">The project's capture switches.</param>
/// <param name="schemas">The contract schema set.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.script.context_read")]
[Permission(Permissions.Script.Generate)]
internal sealed class ResolveScriptGenerationContextCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ICatalogContracts catalog,
    IScriptEnvironmentReader environments,
    ScriptGenerationCapsResolver caps,
    ICaptureOptionsReader captureOptions,
    Lazy<ContractSchemaSet> schemas,
    IAuditTrail audit) : ICommandHandler<ResolveScriptGenerationContextCommand, Result<ScriptGenerationContextResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ScriptGenerationContextResponse>> Handle(
        ResolveScriptGenerationContextCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ResolveScriptGenerationContextCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ScriptGenerationContextResponse>(scopeError);
        }

        if (ValidateBody(command.Body) is { } bodyError)
        {
            return Result.Failure<ScriptGenerationContextResponse>(bodyError);
        }

        return await ResolveAsync(
            command.ProjectId,
            Guid.Parse(command.Body.GetProperty("manual_test_case_id").GetString()!),
            command.Body.GetProperty("environment_key").GetString()!,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<ScriptGenerationContextResponse>> ResolveAsync(
        Guid projectId,
        Guid caseId,
        string environmentKey,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = projectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ScriptGenerationContextResponse>(AuthoringRules.ProjectNotFound);
        }

        var caseRow = await db.QuerySingleOrDefaultAsync<GeneratedScriptCaseRow>(
            GeneratedScriptSql.CaseById,
            new { org_id = orgId, project_id = projectId, case_id = caseId },
            cancellationToken).ConfigureAwait(false);

        if (caseRow is null || caseRow.Deleted || !string.Equals(caseRow.State, "approved", StringComparison.Ordinal))
        {
            return Result.Failure<ScriptGenerationContextResponse>(CaseNotApproved());
        }

        var (resolution, refusal) = await ScriptGenerationLookups
            .EnvironmentAsync(environments, projectId, environmentKey, cancellationToken)
            .ConfigureAwait(false);
        if (resolution is null)
        {
            return Result.Failure<ScriptGenerationContextResponse>(refusal!);
        }

        var steps = ScriptCaseSteps.Parse(caseRow.Steps);
        var testCaseId = await ScriptGenerationLookups
            .SingleLiveLinkAsync(db, catalog, orgId, projectId, caseId, cancellationToken)
            .ConfigureAwait(false);
        Guid? annotationId = null;
        if (testCaseId is { } linked)
        {
            var annotations = await catalog.GetAnnotationIdsAsync(projectId, [linked], cancellationToken).ConfigureAwait(false);
            annotationId = annotations[linked];
        }

        DescribeAudit(caseRow, resolution, steps.Count, projectId);

        var capture = await CaptureAsync(orgId, projectId, cancellationToken).ConfigureAwait(false);
        var limits = caps.Current;
        return Result.Success(new ScriptGenerationContextResponse(
            orgId,
            new ScriptGenerationCaseDto(caseRow.CaseId, caseRow.Code, caseRow.Title, caseRow.Version, testCaseId, annotationId, steps),
            new ScriptGenerationEnvironmentDto(
                resolution.Key,
                resolution.BaseUrl,
                resolution.RevisionHash,
                resolution.AllowedOrigins),
            new ScriptGenerationCapsDto(limits.Pages, limits.Steps, limits.Seconds, limits.DomBytes),
            capture));
    }

    private async ValueTask<ScriptGenerationCaptureDto> CaptureAsync(
        Guid orgId,
        Guid projectId,
        CancellationToken cancellationToken)
    {
        var kinds = await captureOptions.GetAsync(orgId, projectId, cancellationToken).ConfigureAwait(false);

        // An outline follows the effective switch; a screenshot needs the project's own row, as its upload does.
        return new ScriptGenerationCaptureDto(
            kinds.Any(kind => kind.Kind == ArtifactKinds.A11ySnapshot && kind.CaptureEnabled),
            kinds.Any(kind => kind.Kind == ArtifactKinds.Screenshot && kind is { CaptureEnabled: true, HasProjectPolicy: true }),
            GeneratedScriptFileLimits.MaxFiles,
            GeneratedScriptFileLimits.MaxScreenshots);
    }

    private Error? ValidateBody(JsonElement body)
    {
        var verdict = schemas.Value.Validate(ContractSchemaKeys.ScriptGenerationContext, body);

        return verdict.IsValid
            ? null
            : AuthoringErrors.InvalidMany(
                "the request body does not match script-generation-context.v1",
                [.. verdict.Errors.Select(error => new ErrorDetail(error.Path, error.Reason, error.Index))]);
    }

    private void DescribeAudit(GeneratedScriptCaseRow caseRow, ScriptEnvironmentResolution resolution, int stepCount, Guid projectId)
    {
        audit.Describe(new AuditObject(
            "manual_test_case",
            caseRow.CaseId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["manual_test_case_id"] = caseRow.CaseId.ToString("D"),
                ["environment_key"] = resolution.Key,
                ["version_no"] = caseRow.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["step_count"] = stepCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            ProjectId: projectId));
    }

    private static Error CaseNotApproved() =>
        AuthoringErrors.Invalid("/case", "case_not_approved", "the manual test case is not approved in this project");
}
