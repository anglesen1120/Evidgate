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
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.ScriptArtifacts;

/// <summary>
/// Request a presigned <c>PUT</c> for one page file of a generated script
/// (<c>POST /v1/projects/{p}/generated-scripts/{s}/artifacts/upload-url</c>). The script owns the file; the caller's
/// identity travels in the command so the idempotency hash binds the key to that caller.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
/// <param name="Kind">A page outline or a screenshot.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="DeclaredBytes">The declared size in bytes, greater than zero.</param>
/// <param name="Checksum">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="StepNos">The steps of the script bound on the page.</param>
/// <param name="UserId">The signed-in member's user id, or null when the caller is not a member.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header.</param>
internal sealed record RequestGeneratedScriptArtifactUploadUrl(
    Guid ProjectId,
    Guid ScriptId,
    string Kind,
    string MediaType,
    long DeclaredBytes,
    string Checksum,
    int[] StepNos,
    Guid? UserId,
    string? CredentialId,
    string IdempotencyKey)
    : ICommand<Result<UploadUrlResponse>>, IIdempotentCommand;

/// <summary>What the minter stores for one page file.</summary>
/// <param name="OrgId">The owning organization.</param>
/// <param name="ProjectId">The script's project.</param>
/// <param name="ScriptId">The owning script.</param>
/// <param name="StepNos">The steps bound on the page, ascending.</param>
/// <param name="Kind">The file's kind.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="DeclaredBytes">The declared size.</param>
/// <param name="Checksum">The declared checksum.</param>
/// <param name="Owner">The identity that may complete the upload.</param>
internal sealed record ScriptFileMint(
    Guid OrgId,
    Guid ProjectId,
    Guid ScriptId,
    short[] StepNos,
    string Kind,
    string MediaType,
    long DeclaredBytes,
    string Checksum,
    string Owner);

/// <summary>Shape validation of <see cref="RequestGeneratedScriptArtifactUploadUrl"/> before the tenant transaction.</summary>
internal sealed class RequestGeneratedScriptArtifactUploadUrlValidator
    : AbstractValidator<RequestGeneratedScriptArtifactUploadUrl>
{
    /// <summary>The generous cap on the <c>kind</c> length in code points.</summary>
    private const int MaxKindLength = 64;

    /// <summary>The generous cap on the <c>checksum</c> length in code points.</summary>
    private const int MaxChecksumLength = 128;

    /// <summary>Builds the rules.</summary>
    public RequestGeneratedScriptArtifactUploadUrlValidator()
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

        RuleFor(command => command.StepNos)
            .Must(steps => steps is { Length: >= 1 and <= Artifact.MaxScriptSteps })
            .WithErrorCode("invalid_length")
            .Must(steps => steps is null || steps.Length > Artifact.MaxScriptSteps || steps.Distinct().Count() == steps.Length)
            .WithErrorCode("duplicate");
    }
}

/// <summary>
/// Handler of <see cref="RequestGeneratedScriptArtifactUploadUrl"/>: the in-memory refusals first (kind, checksum,
/// size, caller), then the script, its state and its steps, the screenshot opt-in, the shared upload preflight, the
/// duplicate check, the mint under the caller as owner and the presign. Every refusal stores nothing; the presigned
/// URL is a bearer credential and is never logged or audited.
/// </summary>
[AuditedAction("artifact.mint")]
[Permission(Permissions.Script.Generate)]
internal sealed class RequestGeneratedScriptArtifactUploadUrlHandler(
    ArtifactMinter minter,
    MemberUploadPreflight preflight,
    IGeneratedScriptEvidenceTargets scripts,
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IAuditTrail audit)
    : ICommandHandler<RequestGeneratedScriptArtifactUploadUrl, Result<UploadUrlResponse>>
{
    private const string AlreadyStoredSql = """
        select exists (
          select 1
            from public.artifact
           where org_id = @org_id
             and generated_script_id = @script_id
             and kind = @kind
             and checksum = @checksum
             and state = 'ready')
        """;

    /// <inheritdoc />
    public async ValueTask<Result<UploadUrlResponse>> Handle(
        RequestGeneratedScriptArtifactUploadUrl command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Evidence, nameof(RequestGeneratedScriptArtifactUploadUrl));

        if (ShapeRefusal(command) is { } shape)
        {
            return Result.Failure<UploadUrlResponse>(shape);
        }

        if (ScriptArtifactCaller.Owner(principals.Current, command.UserId, command.CredentialId) is not { } owner)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.MemberOrTokenRequired);
        }

        var orgId = scopes.Require().OrgId;
        if (await ScriptRefusalAsync(command, orgId, cancellationToken).ConfigureAwait(false) is { } script)
        {
            return Result.Failure<UploadUrlResponse>(script);
        }

        var policy = await preflight
            .PreflightAsync(orgId, command.ProjectId, command.Kind, command.MediaType, command.DeclaredBytes, cancellationToken)
            .ConfigureAwait(false);
        if (!policy.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(policy.Error!);
        }

        // A page file has one media type per kind, whatever else the kind accepts from other uploaders.
        if (!MediaTypes.IsAllowed([MediaTypeOf(command.Kind)], command.MediaType))
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.MediaTypeNotAllowed);
        }

        return await MintAsync(command, orgId, owner, cancellationToken).ConfigureAwait(false);
    }

    private static Error? ShapeRefusal(RequestGeneratedScriptArtifactUploadUrl command) =>
        !ArtifactKind.IsScriptFile(command.Kind) ? EvidenceErrors.KindUnknown
        : !ArtifactShape.IsChecksum(command.Checksum) ? EvidenceErrors.ChecksumInvalid
        : command.DeclaredBytes <= 0 ? EvidenceErrors.SizeOutOfRange
        : null;

    private static string MediaTypeOf(string kind) =>
        kind == ArtifactKind.Screenshot ? "image/png" : "application/json";

    /// <summary>The refusals that follow from the script itself and from the project's screenshot opt-in.</summary>
    private async ValueTask<Error?> ScriptRefusalAsync(
        RequestGeneratedScriptArtifactUploadUrl command,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        if (EvidenceProjectScope.Project(command.ProjectId, principals.Current?.ProjectScope, scopes.Require().ProjectId) is { } mismatch)
        {
            return mismatch;
        }

        var target = await scripts.FindAsync(orgId, command.ScriptId, cancellationToken).ConfigureAwait(false);
        if (target is null || target.ProjectId != command.ProjectId)
        {
            return EvidenceErrors.ScriptNotFound;
        }

        if (target.Retired)
        {
            return EvidenceErrors.ScriptRetired;
        }

        if (command.StepNos.Except(target.StepNos).Any())
        {
            return EvidenceErrors.ScriptStepUnknown;
        }

        // A screenshot is opt-in: only the project's own row switches it on, never the kind's default.
        if (command.Kind == ArtifactKind.Screenshot
            && await ArtifactKindPolicyReader
                .ReadRowAsync(contexts, orgId, command.ProjectId, ArtifactKind.Screenshot, cancellationToken)
                .ConfigureAwait(false) is not { CaptureEnabled: true })
        {
            return EvidenceErrors.KindDisabled;
        }

        return null;
    }

    private async ValueTask<Result<UploadUrlResponse>> MintAsync(
        RequestGeneratedScriptArtifactUploadUrl command,
        Guid orgId,
        string owner,
        CancellationToken cancellationToken)
    {
        // A later run of generate over the same pages stores nothing new. Two runs at the same instant can both
        // store, at the cost of one of the script's file places.
        var stored = await db
            .ScalarAsync<bool>(
                AlreadyStoredSql,
                new { org_id = orgId, script_id = command.ScriptId, kind = command.Kind, checksum = command.Checksum },
                cancellationToken)
            .ConfigureAwait(false);
        if (stored)
        {
            return Result.Failure<UploadUrlResponse>(EvidenceErrors.ArtifactAlreadyStored);
        }

        var steps = Array.ConvertAll(command.StepNos, step => (short)step);
        Array.Sort(steps);
        var minted = await minter
            .MintScriptFileAsync(
                new ScriptFileMint(
                    orgId,
                    command.ProjectId,
                    command.ScriptId,
                    steps,
                    command.Kind,
                    command.MediaType,
                    command.DeclaredBytes,
                    command.Checksum,
                    owner),
                cancellationToken)
            .ConfigureAwait(false);
        if (!minted.IsSuccess)
        {
            return Result.Failure<UploadUrlResponse>(minted.Error!);
        }

        var record = minted.Value!;
        var presigned = preflight.Presign(orgId, record, command.DeclaredBytes, command.Checksum);
        if (presigned.IsSuccess)
        {
            audit.Describe(new AuditObject("artifact", record.ArtifactId.ToString("D")));
        }

        return presigned;
    }
}
