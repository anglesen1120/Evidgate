using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application.Inputs;
using Evidgate.Modules.Evidence.Application.MemberUploads;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.ManualEvidence;

/// <summary>
/// Request a presigned <c>PUT</c> for one manual result file
/// (<c>POST /v1/manual-runs/{r}/cases/{c}/files/upload-url</c>): the run case of an open manual run owns the file,
/// and the kind, media type, size, checksum, kind policy, quota and presign follow the member upload preflight.
/// The member identity travels in the command so the idempotency hash binds the key to that member.
/// </summary>
/// <param name="ManualRunId">The manual run from the route.</param>
/// <param name="RunCaseId">The run case from the route.</param>
/// <param name="Kind">A screenshot, video or trace.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="DeclaredBytes">The declared size in bytes, greater than zero.</param>
/// <param name="Checksum">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="FileName">The optional file name; cleaned and stored as data only.</param>
/// <param name="UserId">The signed-in member's user id, or null when the caller is not a member.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header.</param>
internal sealed record RequestManualEvidenceUploadUrl(
    Guid ManualRunId,
    Guid RunCaseId,
    string Kind,
    string MediaType,
    long DeclaredBytes,
    string Checksum,
    string? FileName,
    Guid? UserId,
    string? CredentialId,
    string IdempotencyKey)
    : ICommand<Result<UploadUrlResponse>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="RequestManualEvidenceUploadUrl"/> before the tenant transaction.</summary>
internal sealed class RequestManualEvidenceUploadUrlValidator : AbstractValidator<RequestManualEvidenceUploadUrl>
{
    /// <summary>The generous cap on the <c>kind</c> length in code points.</summary>
    private const int MaxKindLength = 64;

    /// <summary>The generous cap on the <c>checksum</c> length in code points.</summary>
    private const int MaxChecksumLength = 128;

    /// <summary>Builds the rules.</summary>
    public RequestManualEvidenceUploadUrlValidator()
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
/// Handler of <see cref="RequestManualEvidenceUploadUrl"/>: the in-memory shape refusals first (manual kind,
/// checksum, size), then the member identity, the open run case under the run lock, the shared upload preflight,
/// the mint under the member as owner and the presign. Every refusal stores nothing; the presigned URL is a bearer
/// credential and is never logged or audited.
/// </summary>
[AuditedAction("artifact.mint")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class RequestManualEvidenceUploadUrlHandler(
    ArtifactMinter minter,
    MemberUploadPreflight preflight,
    IManualRunUploadSlots slots,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IAuditTrail audit)
    : ICommandHandler<RequestManualEvidenceUploadUrl, Result<UploadUrlResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<UploadUrlResponse>> Handle(
        RequestManualEvidenceUploadUrl command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(RequestManualEvidenceUploadUrl));

        if (!ArtifactKind.IsManualEvidence(command.Kind))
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

        // A manual file belongs to a signed-in member, recorded as its owner; a service credential has nobody to
        // own the upload.
        if (command.UserId is not { } userId)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.MemberRequired);
        }

        var scope = scopes.Require();
        var slot = await slots
            .LockOpenAsync(scope.OrgId, command.ManualRunId, command.RunCaseId, cancellationToken)
            .ConfigureAwait(false);
        if (!slot.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(slot.Error!);
        }

        // A run case of another project the request is narrowed away from is the same 404 as an unknown one.
        if (EvidenceProjectScope.Project(slot.Value.ProjectId, principals.Current?.ProjectScope, scope.ProjectId) is not null)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.RunNotFound);
        }

        var policy = await preflight
            .PreflightAsync(scope.OrgId, slot.Value.ProjectId, command.Kind, command.MediaType, command.DeclaredBytes, cancellationToken)
            .ConfigureAwait(false);
        if (!policy.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(policy.Error!);
        }

        // The file name is stored as data only: cleaned of path segments and control/format characters, trimmed and
        // cut to the column's bound keeping the extension. It never reaches the object key or the audit row.
        var fileName = InputFileName.Clean(command.FileName);
        var minted = await minter.MintManualAsync(
            scope.OrgId,
            slot.Value.ProjectId,
            command.ManualRunId,
            command.RunCaseId,
            command.Kind,
            command.MediaType,
            command.DeclaredBytes,
            command.Checksum,
            fileName,
            ArtifactOwnership.InputOwner(userId),
            policy.Value.DefaultSensitivity,
            cancellationToken).ConfigureAwait(false);
        if (!minted.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(minted.Error!);
        }

        var record = minted.Value!;
        var presigned = preflight.Presign(scope.OrgId, record, command.DeclaredBytes, command.Checksum);
        if (!presigned.IsSuccess)
        {
            return presigned;
        }

        audit.Describe(new AuditObject("artifact", record.ArtifactId.ToString("D")));

        return presigned;
    }
}
