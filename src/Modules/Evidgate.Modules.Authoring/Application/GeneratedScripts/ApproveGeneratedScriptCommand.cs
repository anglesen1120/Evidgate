using System.Globalization;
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
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Authoring.Application.GeneratedScripts;

/// <summary>
/// Approves one generated script as an immutable revision: the stored text, its hash, the pinned case version and the
/// approver are frozen, and the script itself stays a draft. Session only: the approver is an active member.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
/// <param name="IfMatch">The raw <c>If-Match</c> header value: the script version the caller read.</param>
/// <param name="Body">The parsed request body carrying <c>content_hash</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record ApproveGeneratedScriptCommand(
    Guid ProjectId,
    Guid ScriptId,
    string IfMatch,
    JsonElement Body,
    string IdempotencyKey) : ICommand<Result<ApproveGeneratedScriptResponse>>, IIdempotentCommand;

/// <summary>Handler of <see cref="ApproveGeneratedScriptCommand"/>.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="principals">The caller, who must be an active member.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="audit">The audit trail.</param>
[AuditedAction("authoring.script.revision_approved")]
[Permission(Permissions.Script.Generate)]
internal sealed class ApproveGeneratedScriptCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IAuditTrail audit) : ICommandHandler<ApproveGeneratedScriptCommand, Result<ApproveGeneratedScriptResponse>>
{
    private const int HashHexLength = 64;

    /// <inheritdoc />
    public async ValueTask<Result<ApproveGeneratedScriptResponse>> Handle(
        ApproveGeneratedScriptCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ApproveGeneratedScriptCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(scopeError);
        }

        var orgId = scopes.Require().OrgId;
        if (await db.ScalarAsync<int?>(AuthoringManualCaseReadSql.ProjectExists, new { project_id = command.ProjectId }, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(AuthoringRules.ProjectNotFound);
        }

        if (ReadHash(command.Body, out var requestedHash) is { } bodyError)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(bodyError);
        }

        if (AuthoringRequestScope.IfMatchVersion(command.IfMatch, out var expectedVersion) is { } ifMatchError)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(ifMatchError);
        }

        var script = await db.QuerySingleOrDefaultAsync<ScriptApprovalRow>(
            ScriptRevisionSql.ScriptForApproval,
            new { org_id = orgId, project_id = command.ProjectId, script_id = command.ScriptId },
            cancellationToken).ConfigureAwait(false);
        if (script is null)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(
                Error.NotFound("the generated script does not exist in this project"));
        }

        if (string.Equals(script.State, "retired", StringComparison.Ordinal)
            && await ReadRevisionAsync(orgId, command.ScriptId, cancellationToken).ConfigureAwait(false) is null)
        {
            // A retire that committed first leaves the loser a 409 whatever If-Match the caller sent; a retired
            // script that already has a revision still replays it below.
            return Result.Failure<ApproveGeneratedScriptResponse>(Refused("script_retired"));
        }

        if (script.Version != expectedVersion)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(AuthoringRequestScope.Stale("generated script", script.Version));
        }

        if (!string.Equals(requestedHash, script.ContentHash, StringComparison.Ordinal)
            || !string.Equals(script.ContentHash, GeneratedScriptIdentityRules.ContentHashOf(script.Content), StringComparison.Ordinal))
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(
                AuthoringErrors.Invalid("/content_hash", "hash_mismatch", "the content hash does not match the stored script text"));
        }

        var existing = await ReadRevisionAsync(orgId, command.ScriptId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            // The approval already stands: a replay stores nothing, so it records no audit and counts no revision.
            audit.Suppress();

            return Result.Success(ToResponse(existing));
        }

        if (await RefusalAsync(orgId, command.ProjectId, script, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(refusal);
        }

        if (await ManualCaseActor.MembershipIdAsync(db, principals, orgId, cancellationToken).ConfigureAwait(false) is not { } approver)
        {
            return Result.Failure<ApproveGeneratedScriptResponse>(
                Error.Denied(ApiErrorCode.NoMembership, "the caller has no active membership in this tenant"));
        }

        return await StoreAsync(orgId, command.ProjectId, script, approver, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Judges the approval body: exactly <c>content_hash</c>, a well-formed <c>sha256:</c> address.</summary>
    private static Error? ReadHash(JsonElement body, out string contentHash)
    {
        contentHash = string.Empty;
        if (body.ValueKind != JsonValueKind.Object)
        {
            return Error.Invalid("the body must be a JSON object", [new ErrorDetail(string.Empty, "invalid_type")]);
        }

        foreach (var member in body.EnumerateObject())
        {
            if (!string.Equals(member.Name, "content_hash", StringComparison.Ordinal))
            {
                return AuthoringErrors.Invalid(
                    "/" + AuthoringText.Brief(member.Name),
                    "unknown_field",
                    "an approval body carries content_hash only");
            }
        }

        if (!body.TryGetProperty("content_hash", out var value))
        {
            return AuthoringErrors.Invalid("/content_hash", "required", "content_hash is required");
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            return AuthoringErrors.Invalid("/content_hash", "invalid_type", "content_hash must be a string");
        }

        var raw = value.GetString()!;
        var hex = raw.StartsWith("sha256:", StringComparison.Ordinal) ? raw["sha256:".Length..] : string.Empty;
        if (hex.Length != HashHexLength || !hex.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            return AuthoringErrors.Invalid(
                "/content_hash", "value_invalid", "content_hash must be sha256: followed by 64 lowercase hex characters");
        }

        contentHash = raw;

        return null;
    }

    /// <summary>The 409 of a script the state machine refuses to approve, or null when every condition holds.</summary>
    private async Task<Error?> RefusalAsync(
        Guid orgId,
        Guid projectId,
        ScriptApprovalRow script,
        CancellationToken cancellationToken)
    {
        if (string.Equals(script.State, "retired", StringComparison.Ordinal))
        {
            return Refused("script_retired");
        }

        if (script.UnboundCount > 0)
        {
            return Refused("unbound_steps");
        }

        if (string.Equals(script.LintState, "failed", StringComparison.Ordinal))
        {
            return Refused("lint_failed");
        }

        var caseRow = await db.QuerySingleOrDefaultAsync<ScriptRevisionCaseRow>(
            ScriptRevisionSql.CaseForShare,
            new { org_id = orgId, project_id = projectId, case_id = script.ManualTestCaseId },
            cancellationToken).ConfigureAwait(false);

        return caseRow is null
            || caseRow.Deleted
            || !string.Equals(caseRow.State, "approved", StringComparison.Ordinal)
            || caseRow.Version != script.ManualCaseVersionNo
            ? Refused("case_not_approved")
            : null;
    }

    private static Error Refused(string reason) => new(
        ApiErrorCode.InvalidTransition,
        "the script cannot be approved as it stands",
        409,
        Retryable: false,
        Details: [new ErrorDetail(string.Empty, reason)]);

    private async ValueTask<Result<ApproveGeneratedScriptResponse>> StoreAsync(
        Guid orgId,
        Guid projectId,
        ScriptApprovalRow script,
        Guid approver,
        CancellationToken cancellationToken)
    {
        var revisionId = Guid.CreateVersion7();
        var inserted = await db.QuerySingleOrDefaultAsync<InsertedRevisionRow>(
            ScriptRevisionSql.InsertRevision,
            new
            {
                id = revisionId,
                org_id = orgId,
                project_id = projectId,
                script_id = script.ScriptId,
                manual_test_case_id = script.ManualTestCaseId,
                manual_case_version_no = script.ManualCaseVersionNo,
                test_case_id = script.TestCaseId,
                content = script.Content,
                content_hash = script.ContentHash,
                lint_state = script.LintState,
                approved_by = approver,
            },
            cancellationToken).ConfigureAwait(false);

        if (inserted is null)
        {
            // Another approval stored the revision first; the unique key decided, so the loser answers that row.
            var existing = await ReadRevisionAsync(orgId, script.ScriptId, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                return Result.Failure<ApproveGeneratedScriptResponse>(
                    Error.Conflict(ApiErrorCode.InvalidTransition, "the script's approval changed concurrently; retry"));
            }

            audit.Suppress();

            return Result.Success(ToResponse(existing));
        }

        audit.Describe(new AuditObject(
            "generated_script",
            script.ScriptId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["revision_id"] = revisionId.ToString("D"),
                ["manual_test_case_id"] = script.ManualTestCaseId.ToString("D"),
                ["version_no"] = script.ManualCaseVersionNo.ToString(CultureInfo.InvariantCulture),
                ["lint_state"] = script.LintState,
                ["bound_count"] = script.BoundCount.ToString(CultureInfo.InvariantCulture),
                ["unbound_count"] = script.UnboundCount.ToString(CultureInfo.InvariantCulture),
                ["not_applicable_count"] = script.NotApplicableCount.ToString(CultureInfo.InvariantCulture),
            },
            ProjectId: projectId));

        scopes.Require().AfterCommit(() => EvidgateTelemetry.RecordScriptRevisionApproved("approved"));

        return Result.Success(
            new ApproveGeneratedScriptResponse(
                script.ScriptId,
                revisionId,
                script.ContentHash,
                script.LintState,
                approver,
                inserted.ApprovedAt),
            201);
    }

    private Task<ScriptRevisionRow?> ReadRevisionAsync(Guid orgId, Guid scriptId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<ScriptRevisionRow>(
            ScriptRevisionSql.RevisionByScript,
            new { org_id = orgId, script_id = scriptId },
            cancellationToken);

    private static ApproveGeneratedScriptResponse ToResponse(ScriptRevisionRow row) => new(
        row.ScriptId,
        row.RevisionId,
        row.ContentHash,
        row.LintState,
        row.ApprovedBy,
        row.ApprovedAt);
}
