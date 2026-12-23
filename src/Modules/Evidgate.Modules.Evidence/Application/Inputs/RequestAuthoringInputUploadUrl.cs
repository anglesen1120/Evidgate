using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Usage.Contracts;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.Inputs;

/// <summary>
/// Request a presigned <c>PUT</c> for one requirement-input artifact
/// (<c>POST /v1/projects/{p}/authoring/inputs/upload-url</c>): the kind, media type, size and checksum are the
/// shape moments, the effective kind policy and the advisory storage-quota peek are the server-side refusals, then
/// the run-less row is minted under the signed-in member as owner and the staging key is presigned. The project is
/// the one the route names; no run, execution key or attempt exists on this path.
/// <para>
/// The member identity (<paramref name="UserId"/>, <paramref name="CredentialId"/>) is resolved by the endpoint from
/// the caller's principal and travels in the command so the idempotency hash binds the key to that member: a replay
/// of the same <c>Idempotency-Key</c> by another principal is 409 <c>idempotency_conflict</c>.
/// </para>
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="Kind"><c>requirement_document</c> or <c>requirement_image</c>.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="DeclaredBytes">The declared size in bytes, greater than zero.</param>
/// <param name="Checksum">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="FileName">The optional file name; cleaned and stored as data only.</param>
/// <param name="UserId">The signed-in member's user id, or null when the caller is not a member.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header.</param>
internal sealed record RequestAuthoringInputUploadUrl(
    Guid ProjectId,
    string Kind,
    string MediaType,
    long DeclaredBytes,
    string Checksum,
    string? FileName,
    Guid? UserId,
    string? CredentialId,
    string IdempotencyKey)
    : ICommand<Result<UploadUrlResponse>>, IIdempotentCommand;

/// <summary>
/// Shape validation of <see cref="RequestAuthoringInputUploadUrl"/> (C2 stage 2, before the tenant transaction):
/// the media type shape, generous caps on the <c>kind</c>, <c>checksum</c> and <c>file_name</c> members, so an
/// over-long value is <c>request_invalid</c> before it reaches the handler. The named refusals (<c>kind_unknown</c>,
/// <c>checksum_invalid</c>, <c>size_out_of_range</c>, <c>kind_disabled</c>, <c>media_type_not_allowed</c>,
/// <c>payload_too_large</c>, <c>quota_exceeded</c>) are produced by the handler through <see cref="EvidenceErrors"/>.
/// </summary>
internal sealed class RequestAuthoringInputUploadUrlValidator : AbstractValidator<RequestAuthoringInputUploadUrl>
{
    /// <summary>The generous cap on the <c>kind</c> length in code points.</summary>
    private const int MaxKindLength = 64;

    /// <summary>The generous cap on the <c>checksum</c> length in code points.</summary>
    private const int MaxChecksumLength = 128;

    /// <summary>Builds the rules.</summary>
    public RequestAuthoringInputUploadUrlValidator()
    {
        RuleFor(command => command.MediaType)
            .Must(ArtifactShape.IsMediaType)
            .WithErrorCode("invalid_length");

        RuleFor(command => command.Kind)
            .Must(kind => kind is null || kind.EnumerateRunes().Count() <= MaxKindLength)
            .WithErrorCode("invalid_length");

        RuleFor(command => command.Checksum)
            .Must(checksum => checksum is null || checksum.EnumerateRunes().Count() <= MaxChecksumLength)
            .WithErrorCode("invalid_length");

        RuleFor(command => command.FileName)
            .Must(name => name is null || name.EnumerateRunes().Count() <= InputFileName.MaxRequestLength)
            .WithErrorCode("too_long");
    }
}

/// <summary>
/// Handler of <see cref="RequestAuthoringInputUploadUrl"/>: the in-memory shape refusals first (requirement kind,
/// checksum, size), then the project scope and member identity, the project status, the effective kind policy
/// (enabled, size cap, media-type allowlist), the advisory <c>artifact_gb_month</c> quota peek, the mint and the
/// presign. Every refusal stores nothing; the presigned URL is a bearer credential and is never logged or audited.
/// </summary>
[AuditedAction("artifact.mint")]
[Permission(Permissions.Authoring.Generate)]
internal sealed class RequestAuthoringInputUploadUrlHandler(
    ArtifactMinter minter,
    IObjectStorage storage,
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IQuotaGate quota,
    IAuditTrail audit)
    : ICommandHandler<RequestAuthoringInputUploadUrl, Result<UploadUrlResponse>>
{
    /// <summary>The project's status, so a missing or other-tenant project is the one 404.</summary>
    private const string ProjectStatusSql = """
        select status
          from public.project
         where org_id = @org_id
           and id = @project_id
        """;

    /// <summary>The <c>project.status</c> that refuses a new upload (migration 0005, 06.4.4 AC2).</summary>
    private const string ProjectDeleted = "deleted";

    /// <summary>The declared-checksum prefix of the 00 §7 content address.</summary>
    private const string ChecksumPrefix = "sha256:";

    /// <inheritdoc />
    public async ValueTask<Result<UploadUrlResponse>> Handle(
        RequestAuthoringInputUploadUrl command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(RequestAuthoringInputUploadUrl));

        // The pure in-memory refusals run before any statement is built: only the two requirement kinds have an
        // input row, the checksum and the declared size must have their contract shapes.
        if (!ArtifactKind.IsRequirement(command.Kind))
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.KindUnknown);
        }

        if (!ArtifactShape.IsChecksum(command.Checksum))
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.ChecksumInvalid);
        }

        if (command.DeclaredBytes <= 0)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.SizeOutOfRange);
        }

        var scope = scopes.Require();
        if (EvidenceProjectScope.Project(command.ProjectId, principals.Current?.ProjectScope, scope.ProjectId) is { } mismatch)
        {
            return Result.Failure<UploadUrlResponse>(mismatch);
        }

        // An authoring input belongs to a signed-in member, recorded as its owner; a caller with no member identity
        // (a service credential) has nobody to own the upload and is refused before any row exists.
        if (command.UserId is not { } userId)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.MemberRequired);
        }

        var policy = await CheckProjectPolicyAndQuotaAsync(scope.OrgId, command, cancellationToken)
            .ConfigureAwait(false);
        if (!policy.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(policy.Error!);
        }

        return await MintAndPresignAsync(scope.OrgId, command, userId, policy.Value, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The server-side refusals before any row exists: the project's status, the effective kind policy (enabled,
    /// size cap, media-type allowlist) and the advisory <c>artifact_gb_month</c> quota peek.
    /// </summary>
    private async Task<Result<EffectiveKindPolicy>> CheckProjectPolicyAndQuotaAsync(
        Guid orgId,
        RequestAuthoringInputUploadUrl command,
        CancellationToken cancellationToken)
    {
        var status = await db
            .QuerySingleOrDefaultAsync<string>(
                ProjectStatusSql,
                new { org_id = orgId, project_id = command.ProjectId },
                cancellationToken)
            .ConfigureAwait(false);
        if (status is null)
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.ProjectNotFound);
        }

        if (string.Equals(status, ProjectDeleted, StringComparison.Ordinal))
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.ProjectDeleting);
        }

        // The same effective kind policy the producer upload-url applies: the project's override row resolved
        // against the static per-kind defaults, so the cap, accepted media types and sensitivity are one answer.
        var policy = await ArtifactKindPolicyReader
            .ReadEffectiveAsync(contexts, orgId, command.ProjectId, command.Kind, cancellationToken)
            .ConfigureAwait(false);
        if (policy is null || !policy.CaptureEnabled)
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.KindDisabled);
        }

        if (command.DeclaredBytes > policy.MaxBytes)
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.PayloadTooLarge);
        }

        if (!MediaTypes.IsAllowed(policy.MediaTypes, command.MediaType))
        {
            return Result.Failure<EffectiveKindPolicy>(EvidenceErrors.MediaTypeNotAllowed);
        }

        // Advisory peek on the period's artifact_gb_month counter: a counter with no room for this file refuses
        // here with 429 before any row is minted. It writes nothing and admits nothing; the declared size converted
        // to the metric's GB-month unit is the quantity a whole month of the file would hold.
        var quantity = command.DeclaredBytes / StorageUsageMath.BytesPerGb;
        var peek = await quota
            .PeekAsync(
                new QuotaCheckRequest(
                    UsageMetric.ArtifactGbMonth,
                    Period: null,
                    command.ProjectId,
                    quantity,
                    IncludeTenantScope: true),
                cancellationToken)
            .ConfigureAwait(false);

        return peek.Blocked
            ? Result.Failure<EffectiveKindPolicy>(EvidenceErrors.StorageQuotaExceeded)
            : Result.Success(policy);
    }

    /// <summary>Mints the run-less row and presigns its staging key, then describes the one audit entry.</summary>
    private async Task<Result<UploadUrlResponse>> MintAndPresignAsync(
        Guid orgId,
        RequestAuthoringInputUploadUrl command,
        Guid userId,
        EffectiveKindPolicy policy,
        CancellationToken cancellationToken)
    {
        // The file name is stored as data only: cleaned of path segments and control/format characters, trimmed and
        // cut to the column's bound keeping the extension. It never reaches the object key.
        var fileName = InputFileName.Clean(command.FileName);
        var minted = await minter.MintInputAsync(
            orgId,
            command.ProjectId,
            command.Kind,
            command.MediaType,
            command.DeclaredBytes,
            command.Checksum,
            fileName,
            ArtifactOwnership.InputOwner(userId),
            policy.DefaultSensitivity,
            cancellationToken).ConfigureAwait(false);
        if (!minted.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(minted.Error!);
        }

        var record = minted.Value!;

        // Presign the staging key. The URL is a bearer credential: never logged, thrown or audited.
        var stagingKey = ArtifactKeyMinter.StagingKey(orgId, record.ArtifactId);
        var presigned = storage.PresignPut(
            new PresignPutRequest(stagingKey, command.DeclaredBytes, command.Checksum[ChecksumPrefix.Length..]));

        audit.Describe(new AuditObject("artifact", record.ArtifactId.ToString("D")));

        return Result.Success(new UploadUrlResponse(
            record.ArtifactId,
            stagingKey,
            presigned.Url,
            presigned.RequiredHeaders,
            presigned.ExpiresAt));
    }
}
