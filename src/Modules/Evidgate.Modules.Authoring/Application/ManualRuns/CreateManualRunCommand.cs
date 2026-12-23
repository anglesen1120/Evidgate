using System.Globalization;
using System.Text.Json;
using Dapper;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.ManualRuns;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Evidgate.Modules.Authoring.Application.ManualRuns;

/// <summary>Starts a manual test run from a selection of cases (<c>POST /v1/projects/{p}/manual-runs</c>).</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The strict JSON object the route read; the handler reads it member by member.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record CreateManualRunCommand(Guid ProjectId, JsonElement Body, string IdempotencyKey)
    : ICommand<Result<ManualRunCreatedDto>>, IIdempotentCommand;

/// <summary>
/// Handler of <see cref="CreateManualRunCommand"/>: it validates the body, refuses a release that cannot be bound and
/// an environment revision that is not visible, then writes the run, its pinned cases and the audit description in
/// the request's own transaction. A refusal leaves no row behind.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, whose credential may be narrowed to one project.</param>
/// <param name="tenant">The request's own tenant context.</param>
/// <param name="releases">The release bind eligibility read, inside this transaction.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.manual_run.create")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class CreateManualRunCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IReleaseTargetReader releases,
    IAuditTrail audit) : ICommandHandler<CreateManualRunCommand, Result<ManualRunCreatedDto>>
{
    private const string EnvironmentRevisionConstraint = "manual_run_environment_revision_fk";

    /// <inheritdoc />
    public async ValueTask<Result<ManualRunCreatedDto>> Handle(CreateManualRunCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(CreateManualRunCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (await RequirementGate.RefusalAsync(db, scopes, principals, tenant, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<ManualRunCreatedDto>(refusal);
        }

        var read = ManualRunBody.Read(command.Body);
        if (!read.IsSuccess)
        {
            return Result.Failure<ManualRunCreatedDto>(read.Error!);
        }

        var request = read.Value;
        if (await ReleaseRefusalAsync(request.ReleaseId, command.ProjectId, cancellationToken).ConfigureAwait(false) is { } unbindable)
        {
            return Result.Failure<ManualRunCreatedDto>(unbindable);
        }

        var orgId = scopes.Require().OrgId;
        var actor = await AuthoringRequestScope.ActorMembershipAsync(db, orgId, principals, cancellationToken).ConfigureAwait(false);
        var runId = Guid.CreateVersion7();

        IReadOnlyList<ManualRunCreateRow> rows;
        try
        {
            rows = await db.QueryAsync<ManualRunCreateRow>(
                SqlOf(request),
                Parameters(orgId, command.ProjectId, runId, request, actor),
                cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.ForeignKeyViolation
            && string.Equals(exception.ConstraintName, EnvironmentRevisionConstraint, StringComparison.Ordinal))
        {
            return Result.Failure<ManualRunCreatedDto>(ManualRunErrors.NotFound);
        }

        var gate = rows[0];
        if (RefusalOf(gate, command.ProjectId) is { } refused)
        {
            return Result.Failure<ManualRunCreatedDto>(refused);
        }

        var cases = PinnedCases(rows, gate, command.ProjectId);

        Describe(command.ProjectId, runId, gate);

        return Result.Success(
            new ManualRunCreatedDto(
                runId,
                ManualRunStates.Open,
                cases,
                new ManualRunExcludedDto(gate.Retired, gate.NotApproved)),
            StatusCodes.Status201Created);
    }

    private async ValueTask<Error?> ReleaseRefusalAsync(Guid? releaseId, Guid projectId, CancellationToken cancellationToken)
    {
        if (releaseId is not { } id)
        {
            return null;
        }

        var target = await releases.FindAsync(id, projectId, cancellationToken).ConfigureAwait(false);
        return target switch
        {
            ReleaseTarget.Bindable => null,
            ReleaseTarget.NotFound => ManualRunErrors.NotFound,
            _ => ManualRunErrors.ReleaseNotActive,
        };
    }

    /// <summary>Why the gate wrote no run, or null when it did.</summary>
    private static Error? RefusalOf(ManualRunCreateRow gate, Guid projectId)
    {
        if (!gate.Visible)
        {
            return ManualRunErrors.NotFound;
        }

        if (gate.Executable == 0)
        {
            return AuthoringErrors.Invalid("/selection", "no_approved_case", "the selection holds no approved case to run");
        }

        if (gate.Executable > ManualRunCreateSql.MaxCases)
        {
            return AuthoringErrors.Invalid(
                "/selection",
                "too_many_cases",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"the selection holds {gate.Executable} approved cases; a run pins at most {ManualRunCreateSql.MaxCases}"));
        }

        // Every approved case is written through the version writer, so a case without a version is a broken
        // invariant, never a request the caller could correct.
        return gate.Unversioned > 0
            ? throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{gate.Unversioned} approved case(s) of project {projectId:D} have no authoring version"))
            : null;
    }

    private static List<ManualRunPinnedCaseDto> PinnedCases(
        IReadOnlyList<ManualRunCreateRow> rows,
        ManualRunCreateRow gate,
        Guid projectId)
    {
        var cases = new List<ManualRunPinnedCaseDto>(gate.Executable);
        foreach (var row in rows)
        {
            if (row.RunCaseId is { } runCaseId)
            {
                cases.Add(new ManualRunPinnedCaseDto(runCaseId, row.ManualTestCaseId!.Value, row.AuthoringVersionId!.Value, row.Position!.Value));
            }
        }

        return cases.Count == gate.Executable
            ? cases
            : throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"the run pinned {cases.Count} case(s) of {gate.Executable} approved cases in project {projectId:D}"));
    }

    private static string SqlOf(ManualRunRequest request) =>
        request.FeatureNodeId is not null
            ? ManualRunCreateSql.ByNode
            : request.RequirementIds is not null
                ? ManualRunCreateSql.ByRequirements
                : ManualRunCreateSql.ByCases;

    private static DynamicParameters Parameters(
        Guid orgId,
        Guid projectId,
        Guid runId,
        ManualRunRequest request,
        Guid? actor)
    {
        var parameters = new DynamicParameters();
        parameters.Add("org_id", orgId);
        parameters.Add("project_id", projectId);
        parameters.Add("run_id", runId);
        parameters.Add("name", request.Name);
        parameters.Add("build_label", request.BuildLabel);
        parameters.Add("environment_revision_id", request.EnvironmentRevisionId);
        parameters.Add("release_id", request.ReleaseId);
        parameters.Add("created_by", actor);
        parameters.Add("max_cases", ManualRunCreateSql.MaxCases);

        if (request.FeatureNodeId is { } nodeId)
        {
            parameters.Add("node_id", nodeId);
            parameters.Add("expected", 1);
        }
        else if (request.RequirementIds is { } requirementIds)
        {
            parameters.Add("ids", requirementIds);
            parameters.Add("expected", requirementIds.Length);
        }
        else
        {
            parameters.Add("ids", request.CaseIds!);
            parameters.Add("expected", request.CaseIds!.Length);
        }

        return parameters;
    }

    // The object id, its state and one count only: the name and build label are customer text, and the audit
    // metadata allowlist holds no key for the exclusion counts.
    private void Describe(Guid projectId, Guid runId, ManualRunCreateRow gate) =>
        audit.Describe(new AuditObject(
            "manual_run",
            runId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["state"] = ManualRunStates.Open,
                ["count"] = gate.Executable.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: projectId));
}
