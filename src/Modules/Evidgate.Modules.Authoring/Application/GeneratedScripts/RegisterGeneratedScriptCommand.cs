using System.Globalization;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>Registers one generated script with its step bindings as a draft row, idempotently under its derived id.</summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Body">The parsed request body, judged against <c>generated-script.v1</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RegisterGeneratedScriptCommand(Guid ProjectId, JsonElement Body, string IdempotencyKey)
    : ICommand<Result<RegisterGeneratedScriptResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="RegisterGeneratedScriptCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="catalog">Answers which linked catalog cases are archived.</param>
/// <param name="environments">Reads the environment's current revision.</param>
/// <param name="caps">The exploration caps in force.</param>
/// <param name="schemas">The contract schema set.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.script.created")]
[Permission(Permissions.Script.Generate)]
internal sealed class RegisterGeneratedScriptCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ICatalogContracts catalog,
    IScriptEnvironmentReader environments,
    ScriptGenerationCapsResolver caps,
    Lazy<ContractSchemaSet> schemas,
    IAuditTrail audit) : ICommandHandler<RegisterGeneratedScriptCommand, Result<RegisterGeneratedScriptResponse>>
{
    /// <summary>The largest content accepted: 256 KiB of UTF-8.</summary>
    internal const int MaxContentBytes = 262_144;

    /// <inheritdoc />
    public async ValueTask<Result<RegisterGeneratedScriptResponse>> Handle(
        RegisterGeneratedScriptCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(RegisterGeneratedScriptCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<RegisterGeneratedScriptResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = command.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<RegisterGeneratedScriptResponse>(AuthoringRules.ProjectNotFound);
        }

        var (request, parseError) = GeneratedScriptRequestParser.Parse(command.Body, schemas.Value);
        if (parseError is not null)
        {
            return Result.Failure<RegisterGeneratedScriptResponse>(parseError);
        }

        var identity = GeneratedScriptIdentityRules.Derive(
            orgId,
            command.ProjectId,
            request!.CaseId,
            request.CaseVersionNo,
            request.EnvironmentKey,
            request.EnvironmentRevisionHash,
            request.Content);

        if (CheckContent(identity, request) is { } contentError)
        {
            return Result.Failure<RegisterGeneratedScriptResponse>(contentError);
        }

        var existing = await ReadRowAsync(orgId, command.ProjectId, identity.ScriptId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            // The id covers the content, so a stored row under it is this script, whatever its state is now.
            return Replayed(existing);
        }

        var (admission, refusal) = await AdmitAsync(orgId, command.ProjectId, request, cancellationToken).ConfigureAwait(false);

        return refusal is not null
            ? Result.Failure<RegisterGeneratedScriptResponse>(refusal)
            : await WriteAsync(orgId, command.ProjectId, request, identity, admission!, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Judges a new script against the case, the environment and the caller, in that order.</summary>
    private async Task<(Admission? Value, Error? Refusal)> AdmitAsync(
        Guid orgId,
        Guid projectId,
        GeneratedScriptRequest request,
        CancellationToken cancellationToken)
    {
        var (caseRow, caseError) = await ApprovedCaseAsync(orgId, projectId, request, cancellationToken).ConfigureAwait(false);
        if (caseError is not null)
        {
            return (null, caseError);
        }

        var caseSteps = ScriptCaseSteps.Parse(caseRow!.Steps);
        var error = CheckSteps(request.Steps, caseSteps.Count, caps.Current.Steps)
            ?? await CheckEnvironmentAsync(projectId, request, cancellationToken).ConfigureAwait(false)
            ?? CheckLocatorSecrets(request.Steps);
        if (error is not null)
        {
            return (null, error);
        }

        if (await ActingMembershipAsync(orgId, cancellationToken).ConfigureAwait(false) is not { } actor)
        {
            return (null, Error.Denied(ApiErrorCode.NoMembership, "the caller has no active membership in this tenant"));
        }

        var testCaseId = await ScriptGenerationLookups
            .SingleLiveLinkAsync(db, catalog, orgId, projectId, request.CaseId, cancellationToken)
            .ConfigureAwait(false);

        return (new Admission(actor, testCaseId), null);
    }

    private static Error? CheckContent(GeneratedScriptIdentity identity, GeneratedScriptRequest request)
    {
        var bytes = Encoding.UTF8.GetByteCount(request.Content);
        if (bytes > MaxContentBytes)
        {
            return new Error(
                ApiErrorCode.PayloadTooLarge,
                "the script content exceeds 262144 UTF-8 bytes",
                413,
                Retryable: false,
                Details: [new ErrorDetail("/content", "payload_too_large", Limit: MaxContentBytes, Actual: bytes)]);
        }

        if (!string.Equals(request.ContentHash, identity.ContentHash, StringComparison.Ordinal))
        {
            return AuthoringErrors.Invalid("/content_hash", "hash_mismatch", "the content hash does not match the content");
        }

        return GeneratedScriptIdentityRules.HasMatchingMarker(request.Content, identity.ScriptId)
            ? null
            : AuthoringErrors.Invalid("/content", "script_id_mismatch", "the first content line does not name the derived script id");
    }

    private async Task<GeneratedScriptRow?> ReadRowAsync(Guid orgId, Guid projectId, Guid scriptId, CancellationToken cancellationToken)
    {
        return await db.QuerySingleOrDefaultAsync<GeneratedScriptRow>(
            GeneratedScriptSql.ScriptRow,
            new { org_id = orgId, project_id = projectId, script_id = scriptId },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<(GeneratedScriptCaseRow? Row, Error? Error)> ApprovedCaseAsync(
        Guid orgId,
        Guid projectId,
        GeneratedScriptRequest request,
        CancellationToken cancellationToken)
    {
        var row = await db.QuerySingleOrDefaultAsync<GeneratedScriptCaseRow>(
            GeneratedScriptSql.CaseById,
            new { org_id = orgId, project_id = projectId, case_id = request.CaseId },
            cancellationToken).ConfigureAwait(false);

        if (row is null || row.Deleted || !string.Equals(row.State, "approved", StringComparison.Ordinal) || row.Version != request.CaseVersionNo)
        {
            return (null, AuthoringErrors.Invalid("/case", "case_not_approved", "the manual test case is not approved at that version"));
        }

        return (row, null);
    }

    private static Error? CheckSteps(IReadOnlyList<GeneratedScriptStepInput> steps, int caseStepCount, int cap)
    {
        var contiguous = steps.Count > 0 && steps.Select(step => step.No).SequenceEqual(Enumerable.Range(1, steps.Count));

        if (!contiguous || steps.Count != caseStepCount || steps.Count > cap)
        {
            return AuthoringErrors.Invalid(
                "/steps",
                "schema_invalid",
                "the steps must be numbered 1..n for every step of the approved case, within the step cap");
        }

        return null;
    }

    private async Task<Error?> CheckEnvironmentAsync(
        Guid projectId,
        GeneratedScriptRequest request,
        CancellationToken cancellationToken)
    {
        var (resolution, refusal) = await ScriptGenerationLookups
            .EnvironmentAsync(environments, projectId, request.EnvironmentKey, cancellationToken)
            .ConfigureAwait(false);
        if (resolution is null)
        {
            return refusal;
        }

        return string.Equals(resolution.RevisionHash, request.EnvironmentRevisionHash, StringComparison.Ordinal)
            ? null
            : ScriptGenerationLookups.EnvironmentRefused("environment_not_approved");
    }

    private static Error? CheckLocatorSecrets(IReadOnlyList<GeneratedScriptStepInput> steps)
    {
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if ((step.LocatorValue is { } value && SecretShape.ValueLooksSecret(value))
                || (step.LocatorName is { } name && SecretShape.ValueLooksSecret(name)))
            {
                return Error.Unprocessable(
                    ApiErrorCode.LocatorPolicyViolation,
                    "a locator value or name is shaped like a credential",
                    [new ErrorDetail(string.Create(CultureInfo.InvariantCulture, $"/steps/{index}/locator"), "secret_shaped")]);
            }
        }

        return null;
    }

    private async Task<Guid?> ActingMembershipAsync(Guid orgId, CancellationToken cancellationToken)
    {
        var current = principals.Current;
        if (current is null)
        {
            return null;
        }

        if (current.Kind == PrincipalKind.Member)
        {
            return await ManualCaseActor.MembershipIdAsync(db, principals, orgId, cancellationToken).ConfigureAwait(false);
        }

        if (current.Kind != PrincipalKind.ApiToken || current.TokenCreatorMembershipId is not { } creator)
        {
            return null;
        }

        return await db.ScalarAsync<Guid?>(
            GeneratedScriptSql.MembershipActive,
            new { org_id = orgId, membership_id = creator },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<RegisterGeneratedScriptResponse>> WriteAsync(
        Guid orgId,
        Guid projectId,
        GeneratedScriptRequest request,
        GeneratedScriptIdentity identity,
        Admission admission,
        CancellationToken cancellationToken)
    {
        var counts = new StepCounts(
            request.Steps.Count(step => step.BindingState == "bound"),
            request.Steps.Count(step => step.BindingState == "unbound"),
            request.Steps.Count(step => step.BindingState == "not_applicable"));

        var inserted = await db.ScalarAsync<Guid?>(
            GeneratedScriptSql.InsertScript,
            new
            {
                id = identity.ScriptId,
                org_id = orgId,
                project_id = projectId,
                manual_test_case_id = request.CaseId,
                manual_case_version_no = request.CaseVersionNo,
                test_case_id = admission.TestCaseId,
                environment_name = request.EnvironmentKey,
                environment_url_hash = request.EnvironmentRevisionHash,
                content = request.Content,
                content_hash = identity.ContentHash,
                lint_state = "unavailable",
                bound_count = counts.Bound,
                unbound_count = counts.Unbound,
                not_applicable_count = counts.NotApplicable,
                created_by = admission.MembershipId,
            },
            cancellationToken).ConfigureAwait(false);

        if (inserted is null)
        {
            // Another request stored the same derived id first; the unique key decided, so the loser answers that row.
            var existing = await ReadRowAsync(orgId, projectId, identity.ScriptId, cancellationToken).ConfigureAwait(false);

            return existing is not null ? Replayed(existing) : Conflict();
        }

        await db.ExecuteAsync(
            GeneratedScriptSql.InsertSteps,
            new
            {
                org_id = orgId,
                project_id = projectId,
                script_id = identity.ScriptId,
                steps = GeneratedScriptStore.StepsJson(request.Steps),
            },
            cancellationToken).ConfigureAwait(false);

        await TestabilityStore.MeasureAsync(db, orgId, projectId, cancellationToken).ConfigureAwait(false);

        Describe(projectId, request, identity.ScriptId, counts);

        return Result.Success(
            new RegisterGeneratedScriptResponse(identity.ScriptId, "draft", "unavailable", identity.ContentHash, 1),
            201);
    }

    private void Describe(Guid projectId, GeneratedScriptRequest request, Guid scriptId, StepCounts counts) =>
        audit.Describe(new AuditObject(
            "generated_script",
            scriptId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["manual_test_case_id"] = request.CaseId.ToString("D"),
                ["environment_key"] = request.EnvironmentKey,
                ["version_no"] = request.CaseVersionNo.ToString(CultureInfo.InvariantCulture),
                ["state"] = "draft",
                ["step_count"] = request.Steps.Count.ToString(CultureInfo.InvariantCulture),
                ["bound_count"] = counts.Bound.ToString(CultureInfo.InvariantCulture),
                ["unbound_count"] = counts.Unbound.ToString(CultureInfo.InvariantCulture),
                ["not_applicable_count"] = counts.NotApplicable.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: projectId));

    private Result<RegisterGeneratedScriptResponse> Replayed(GeneratedScriptRow row)
    {
        // A replay stored nothing new, so the request's audit action must not record a creation.
        audit.Suppress();

        return Result.Success(new RegisterGeneratedScriptResponse(
            row.ScriptId,
            row.State,
            row.LintState,
            row.ContentHash,
            row.Version));
    }

    private static Result<RegisterGeneratedScriptResponse> Conflict() =>
        Result.Failure<RegisterGeneratedScriptResponse>(
            Error.Conflict(ApiErrorCode.IdempotencyConflict, "a different script is already stored under this id"));

    private sealed record Admission(Guid MembershipId, Guid? TestCaseId);

    private sealed record StepCounts(int Bound, int Unbound, int NotApplicable);
}
