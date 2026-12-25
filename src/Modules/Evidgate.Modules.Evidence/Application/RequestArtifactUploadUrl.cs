using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// Request a presigned <c>PUT</c> for one planned artifact (06.1.2 §5, <c>POST /v1/artifacts/upload-url</c>): the
/// run scope, the caller's bound producer slot, the manifest's planned <c>(execution_key, attempt_no)</c> and the
/// kind policy are checked, then the row is minted and its staging key presigned. <c>org_id</c> and
/// <c>project_id</c> are never command members — they come from the C2 tenant transaction (00 §5.4.1, T3).
/// <para>
/// <paramref name="CredentialId"/> is the caller's stable credential id, resolved by the
/// endpoint from <c>IRequestPrincipalAccessor</c> and passed in so the handler can bind the producer slot (T9/T85)
/// without a second principal lookup. They are server-derived, never request input, and are part of the idempotency
/// hash: a replay of the same <c>Idempotency-Key</c> by a different token identity is a 409
/// <c>idempotency_conflict</c>, so one principal can never receive another's stored presigned URL without the
/// producer-slot check. They are never serialized into a response or the request DTO.
/// </para>
/// </summary>
/// <param name="RunId">The run the artifact was captured in.</param>
/// <param name="ProducerId">The manifest shard's deterministic producer id (T54).</param>
/// <param name="ExecutionKey">The attempt's execution key, sha256 hex (00 §7).</param>
/// <param name="AttemptNo">The attempt number within the execution key, at least 1.</param>
/// <param name="Kind">One of the 00 §7 artifact kinds.</param>
/// <param name="MediaType">The declared media type, 1–255 characters.</param>
/// <param name="DeclaredBytes">The declared size in bytes, greater than zero.</param>
/// <param name="Checksum">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c> (00 §9.1, T92).</param>
/// <param name="Sensitivity">
/// The caller's optional, raise-only classification: null (absent) or <c>sensitive</c>. The stored sensitivity is
/// <c>sensitive</c> when this says so or the kind policy does; it can never lower the policy's. It is serialized
/// only when set, so the idempotency hash of a request without it is the one it always had.
/// </param>
internal sealed record RequestArtifactUploadUrl(
    Guid RunId,
    string ProducerId,
    string ExecutionKey,
    int AttemptNo,
    string Kind,
    string MediaType,
    long DeclaredBytes,
    string Checksum,
    string? CredentialId,
    string IdempotencyKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Sensitivity = null)
    : ICommand<Result<UploadUrlResponse>>, IIdempotentCommand;

/// <summary>
/// Shape validation of <see cref="RequestArtifactUploadUrl"/> (C2 stage 2, before the tenant transaction): the
/// execution key, the attempt number, the media type and the producer id, all of which the database also constrains
/// (<c>artifact_execution_key_check</c>, <c>artifact_attempt_no_check</c>, <c>artifact_media_type_check</c>,
/// <c>producer_slot_producer_id_check</c>), plus generous caps on the <c>kind</c> and <c>checksum</c> length so a
/// multi-megabyte string is refused as <c>request_invalid</c> before it reaches the handler. Reasons are the
/// lower_snake vocabulary the other validators use (00 §9.2); the named 422 codes are produced by the handler
/// through <see cref="EvidenceErrors"/>, because a validator failure can only ever surface as
/// <c>request_invalid</c> with the code as a detail reason (the <c>Error.Unprocessable</c> contract).
/// </summary>
internal sealed class RequestArtifactUploadUrlValidator : AbstractValidator<RequestArtifactUploadUrl>
{
    /// <summary>The generous cap on the <c>kind</c> length in code points; a longer value is a client error.</summary>
    private const int MaxKindLength = 64;

    /// <summary>The generous cap on the <c>checksum</c> length in code points; a longer value is a client error.</summary>
    private const int MaxChecksumLength = 128;

    /// <summary>Builds the rules.</summary>
    public RequestArtifactUploadUrlValidator()
    {
        RuleFor(command => command.ExecutionKey)
            .Must(ArtifactShape.IsExecutionKey)
            .WithErrorCode("invalid_format");

        RuleFor(command => command.AttemptNo)
            .GreaterThanOrEqualTo(1)
            .WithErrorCode("out_of_range");

        RuleFor(command => command.MediaType)
            .Must(ArtifactShape.IsMediaType)
            .WithErrorCode("invalid_length");

        RuleFor(command => command.ProducerId)
            .Must(producerId => producerId is not null
                && producerId.Length is >= 1 and <= ProducerSlotLimits.MaxProducerIdLength)
            .WithErrorCode("invalid_length");

        // Only the length is bounded here: a null or in-range malformed value still reaches the handler and gets
        // its named code (kind_unknown / checksum_invalid), while an over-long one is a request_invalid.
        RuleFor(command => command.Kind)
            .Must(kind => kind is null || kind.EnumerateRunes().Count() <= MaxKindLength)
            .WithErrorCode("invalid_length");

        RuleFor(command => command.Checksum)
            .Must(checksum => checksum is null || checksum.EnumerateRunes().Count() <= MaxChecksumLength)
            .WithErrorCode("invalid_length");

        // Raise-only: the one accepted value is `sensitive`. `normal` is refused because the member can never lower
        // what the kind policy decided; the check is exact (ordinal), so `Sensitive` is refused too.
        RuleFor(command => command.Sensitivity)
            .Must(sensitivity => sensitivity is null || string.Equals(sensitivity, ArtifactSensitivity.Sensitive, StringComparison.Ordinal))
            .WithErrorCode("invalid_value");
    }
}

/// <summary>
/// Handler of <see cref="RequestArtifactUploadUrl"/> (06.1.2 §5): the pure in-memory shape refusals first (kind,
/// checksum, size, token identity), then inside ONE tenant transaction (1) the run scope, (2) the effective kind
/// policy (the project's row resolved against the static per-kind defaults, 06.1.2-T3.1), (3) the planned
/// <c>(execution_key, attempt_no)</c> pair, (4) the producer-slot binding, (5) the mint and (6) the presign. Every
/// refusal is a named 00 §9.2 code; the presigned URL is a bearer credential and is never logged, thrown or
/// audited (S3).
/// </summary>
/// <remarks>
/// The audit action is <c>artifact.mint</c>: this command mints the same <c>artifact</c> row as
/// <see cref="CreateArtifactRecord"/>, and <see cref="ArtifactMinter"/> never describes an object itself, so exactly
/// one audit entry is written per request.
/// </remarks>
[AuditedAction("artifact.mint")]
[Permission(Permissions.Artifact.Write)]
internal sealed partial class RequestArtifactUploadUrlHandler(
    IRunPlanReader runs,
    IProducerRegistry producers,
    ArtifactMinter minter,
    IObjectStorage storage,
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    ITenantScopeAccessor scopes,
    IAuditTrail audit,
    IAgentJobAccess jobs,
    IRequestPrincipalAccessor principals)
    : ICommandHandler<RequestArtifactUploadUrl, Result<UploadUrlResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<UploadUrlResponse>> Handle(RequestArtifactUploadUrl command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(RequestArtifactUploadUrl));

        if (ShapeRefusal(command) is { } shapeRefusal)
        {
            return Result.Failure<UploadUrlResponse>(shapeRefusal);
        }

        var scope = scopes.Require();
        var identityId = AgentCaller.IdentityId(principals.Current);

        // An agent uploads only through a job of the run whose lease it holds or held; an unknown, foreign or
        // never-held job is the one 404 before the run is read, so the answer says nothing about the run.
        var held = await ResolveJobAsync(command, identityId, cancellationToken).ConfigureAwait(false);
        if (!held.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(held.Error!);
        }

        // An agent's project is its job's; a non-agent's is the credential's (an org-scoped token names none).
        if ((held.Value?.ProjectId ?? scope.ProjectId) is not { } projectId)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.ProjectRequired);
        }

        // (1-3) The run scope, the effective kind policy and the planned (execution_key, attempt_no) pair.
        var plan = await ReadPlanAsync(command, scope.OrgId, projectId, cancellationToken).ConfigureAwait(false);
        if (!plan.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(plan.Error!);
        }

        // A caller with no token identity can never bind a slot: refuse it before the registry is called. It sits
        // after the run and policy checks so an unknown run stays the 404 every principal gets, never a 403 oracle.
        if (command.CredentialId is null)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.NoTokenIdentity);
        }

        // The agent's slot lock (job row, then lease) and the job's own shard gate: a stale lease answers 409 and an
        // execution key planned in another shard answers 422, both before the binding, the mint or the presign.
        var lease = await LockLeaseAsync(command, identityId, held.Value, cancellationToken).ConfigureAwait(false);
        if (!lease.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(lease.Error!);
        }

        // (4) Bind the producer slot to its owner on the first accepted write (T9/T85): the job for an agent, the
        // credential otherwise. The registry's own error is returned verbatim (unknown_producer 422,
        // producer_slot_taken 403), and a failure rolls the tenant transaction back.
        var binding = await producers.BindOrCheckAsync(
            command.RunId,
            command.ProducerId,
            lease.Value?.ProducerOwnerId ?? command.CredentialId,
            cancellationToken).ConfigureAwait(false);
        if (!binding.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(binding.Error!);
        }

        return await MintAsync(command, scope.OrgId, projectId, plan.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The pure in-memory shape refusals, in the same relative order as CreateArtifactRecord.</summary>
    private static Error? ShapeRefusal(RequestArtifactUploadUrl command)
    {
        // The pure in-memory refusals run before any statement is built (F1): the kind, the checksum and the size,
        // in the same relative order as CreateArtifactRecord (06.1.1 §5). A malformed body therefore costs no
        // database work, kind_unknown is reachable, and the answer no longer depends on the run's or slot's state.
        if (!ArtifactKind.IsKnown(command.Kind))
        {
            return EvidenceErrors.KindUnknown;
        }

        // The two requirement kinds are project inputs, owned by the member who uploads them and belonging to no
        // run; the producer path captures run evidence only.
        if (ArtifactKind.IsRequirement(command.Kind))
        {
            return EvidenceErrors.InputKindNotProducible;
        }

        if (!ArtifactShape.IsChecksum(command.Checksum))
        {
            return EvidenceErrors.ChecksumInvalid;
        }

        return command.DeclaredBytes <= 0 ? EvidenceErrors.SizeOutOfRange : null;
    }

    /// <summary>The run scope, the effective kind policy and the planned key, on the job's project for an agent.</summary>
    private async ValueTask<Result<UploadPlan>> ReadPlanAsync(
        RequestArtifactUploadUrl command, Guid orgId, Guid projectId, CancellationToken cancellationToken)
    {
        // (1) Run scope: RLS makes another tenant's run invisible, so an unknown id and a foreign id are the
        // same null, and the project must not be deleting.
        var run = await runs.FindAsync(command.RunId, command.ExecutionKey, cancellationToken).ConfigureAwait(false);
        if (run is null || run.ProjectId != projectId)
        {
            return Result.Failure<UploadPlan>(EvidenceErrors.RunNotFound);
        }

        if (ArtifactMinter.DeletingRefusal(run) is { } deleting)
        {
            return Result.Failure<UploadPlan>(deleting);
        }

        // (2) Kind policy, one statement plus the resolution. The row is no longer the only authority: the static
        // per-kind defaults apply when the project has no row for the kind, so a kind that has a default is
        // captured with it. A kind with neither a row nor a default, and a row whose capture switch is off, are the
        // same fail-closed 422 kind_disabled.
        var policy = await ArtifactKindPolicyReader
            .ReadEffectiveAsync(contexts, orgId, projectId, command.Kind, cancellationToken)
            .ConfigureAwait(false);
        if (policy is null || !policy.CaptureEnabled)
        {
            return Result.Failure<UploadPlan>(EvidenceErrors.KindDisabled);
        }

        // The run's stored capture document pins what it was created with: a kind it switched off stays refused
        // for this run even after the project re-enables it.
        if (run.KindsDisabledAtCreate.Contains(command.Kind, StringComparer.Ordinal))
        {
            return Result.Failure<UploadPlan>(EvidenceErrors.KindDisabled);
        }

        if (command.DeclaredBytes > policy.MaxBytes)
        {
            return Result.Failure<UploadPlan>(EvidenceErrors.PayloadTooLarge);
        }

        if (!MediaTypeAllowed(policy.MediaTypes, command.MediaType))
        {
            return Result.Failure<UploadPlan>(EvidenceErrors.MediaTypeNotAllowed);
        }

        // (3) The (execution_key, attempt_no) pair must be planned. planned_execution has no attempt_no column, so
        // only the key's membership is checked here; the attempt number is validated for shape (>= 1).
        return ArtifactMinter.PlanRefusal(run) is { } unplanned
            ? Result.Failure<UploadPlan>(unplanned)
            : Result.Success(new UploadPlan(run, RaisedSensitivity(policy.DefaultSensitivity, command.Sensitivity)));
    }

    /// <summary>The policy's sensitivity, raised to <c>sensitive</c> when the caller asked; never lowered.</summary>
    private static string RaisedSensitivity(string policySensitivity, string? requested) =>
        requested is ArtifactSensitivity.Sensitive ? ArtifactSensitivity.Sensitive : policySensitivity;

    /// <summary>The mint, the presign of the staging key and the one audit description.</summary>
    private async ValueTask<Result<UploadUrlResponse>> MintAsync(
        RequestArtifactUploadUrl command, Guid orgId, Guid projectId, UploadPlan plan, CancellationToken cancellationToken)
    {
        // (5) The mint. The upload-url body carries no client object key, so object_key_not_allowed is structurally
        // unreachable on this path. The resolved policy already carries the sensitivity.
        var minted = await minter.MintAsync(
            orgId,
            projectId,
            command.RunId,
            command.ExecutionKey,
            command.AttemptNo,
            command.Kind,
            command.MediaType,
            command.DeclaredBytes,
            command.Checksum,
            command.CredentialId,
            cancellationToken,
            plan.DefaultSensitivity,
            plan.Run).ConfigureAwait(false);
        if (!minted.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(minted.Error!);
        }

        var record = minted.Value!;

        // (6) Presign the staging key. The URL is a bearer credential: it is never logged, thrown or audited (S3).
        var stagingKey = ArtifactKeyMinter.StagingKey(orgId, record.ArtifactId);
        var presigned = storage.PresignPut(
            new PresignPutRequest(stagingKey, command.DeclaredBytes, ChecksumHex(command.Checksum)));

        audit.Describe(new AuditObject("artifact", record.ArtifactId.ToString("D")));

        return Result.Success(new UploadUrlResponse(
            record.ArtifactId,
            stagingKey,
            presigned.Url,
            presigned.RequiredHeaders,
            presigned.ExpiresAt,
            record.Sensitivity));
    }

    /// <summary>
    /// True when <paramref name="mediaType"/> is one of the policy's accepted types (06.1.2 §5): the bare type
    /// (parameters after <c>;</c> stripped) is compared case-insensitively and <em>verbatim</em> — surrounding
    /// whitespace and control characters are not trimmed away, so the string the policy accepts is exactly the
    /// string that is persisted. A control character anywhere in the type is refused.
    /// </summary>
    private static bool MediaTypeAllowed(string[] allowed, string? mediaType) => MediaTypes.IsAllowed(allowed, mediaType);

    /// <summary>The 64 lowercase hex characters of a validated <c>sha256:&lt;hex&gt;</c> checksum (the presign form).</summary>
    private static string ChecksumHex(string checksum) => checksum["sha256:".Length..];
}
