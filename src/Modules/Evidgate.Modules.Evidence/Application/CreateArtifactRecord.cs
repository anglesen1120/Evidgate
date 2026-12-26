using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Application.ScriptArtifacts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Contracts;
using FluentValidation;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// Mint one artifact row for a planned <c>(execution_key, attempt_no)</c> before the <c>case_attempt</c> exists
/// (06.1.1 §5, T17). The object key is chosen by the server only: the command carries no key, and a
/// <paramref name="ClientObjectKey"/> is refused outright (AC1). <c>org_id</c> and <c>project_id</c> are never
/// command members — they come from the C2 tenant transaction (00 §5.4.1, T3).
/// </summary>
/// <param name="RunId">The run the artifact was captured in (no FK yet; 05.2.1-T1 creates <c>run</c>).</param>
/// <param name="ExecutionKey">The attempt's execution key, sha256 hex (00 §7).</param>
/// <param name="AttemptNo">The attempt number within the execution key, at least 1.</param>
/// <param name="Kind">One of the 00 §7 artifact kinds.</param>
/// <param name="MediaType">The declared media type, 1–255 characters.</param>
/// <param name="DeclaredBytes">The declared size in bytes, greater than zero.</param>
/// <param name="Checksum">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="ClientObjectKey">A client-supplied object key, if any; always refused (AC1).</param>
/// <param name="OwnerCredentialId">The stable ingest-token identity that owns the new upload.</param>
internal sealed record CreateArtifactRecord(
    Guid RunId,
    string ExecutionKey,
    int AttemptNo,
    string Kind,
    string MediaType,
    long DeclaredBytes,
    string Checksum,
    string? ClientObjectKey,
    string? OwnerCredentialId)
    : ICommand<Result<ArtifactRecord>>;

/// <summary>The mint result (06.1.1 §5): the row's id, its server-chosen key and its state.</summary>
/// <param name="ArtifactId">The minted artifact's UUIDv7 id.</param>
/// <param name="ObjectKey">The server-chosen object key (FR-06-1).</param>
/// <param name="State">The stored state, <c>pending_upload</c> (00 §8.4).</param>
/// <param name="Sensitivity">The stored <c>sensitivity</c> of the minted row, <c>normal</c> or <c>sensitive</c>.</param>
internal sealed record ArtifactRecord(Guid ArtifactId, string ObjectKey, string State, string Sensitivity);

/// <summary>
/// Shape validation of <see cref="CreateArtifactRecord"/> (C2 stage 2, before the tenant transaction): the
/// execution key, the attempt number and the media type, all of which the database also constrains
/// (<c>artifact_execution_key_check</c>, <c>artifact_attempt_no_check</c>, <c>artifact_media_type_check</c>).
/// Reasons are the lower_snake vocabulary the other validators use (00 §9.2); the four named 422 codes of
/// 06.1.1 §5 are produced by the handler through <see cref="EvidenceErrors"/>, because a validator failure can
/// only ever surface as <c>request_invalid</c> with the code as a detail reason (the <c>Error.Unprocessable</c>
/// contract).
/// </summary>
internal sealed class CreateArtifactRecordValidator : AbstractValidator<CreateArtifactRecord>
{
    /// <summary>Builds the rules.</summary>
    public CreateArtifactRecordValidator()
    {
        RuleFor(command => command.ExecutionKey)
            .Must(ArtifactShape.IsExecutionKey)
            .WithErrorCode("invalid_format")
            .When(command => command.ClientObjectKey is null);

        RuleFor(command => command.AttemptNo)
            .GreaterThanOrEqualTo(1)
            .WithErrorCode("out_of_range")
            .When(command => command.ClientObjectKey is null);

        RuleFor(command => command.MediaType)
            .Must(ArtifactShape.IsMediaType)
            .WithErrorCode("invalid_length")
            .When(command => command.ClientObjectKey is null);
    }
}

/// <summary>
/// Handler of <see cref="CreateArtifactRecord"/>: the four 06.1.1 §5 refusals in the C2 order (client key, kind,
/// checksum, size) return before any statement is built, then the row is minted through <see cref="ArtifactMinter"/>
/// — <c>default_sensitivity</c> resolved server-side from <c>artifact_kind_policy</c> with the
/// <see cref="ArtifactSensitivity.ForKind"/> fallback, the key minted by <see cref="ArtifactKeyMinter"/>, and the
/// row inserted in state <c>pending_upload</c> with <c>scan_state</c> <c>pending</c> and no attempt (AC2, T17, T19).
/// </summary>
[AuditedAction("artifact.mint")]
[Permission(Permissions.Artifact.Write)]
internal sealed partial class CreateArtifactRecordHandler(
    ArtifactMinter minter,
    ITenantScopeAccessor scopes,
    IAuditTrail audit)
    : ICommandHandler<CreateArtifactRecord, Result<ArtifactRecord>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ArtifactRecord>> Handle(CreateArtifactRecord command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(CreateArtifactRecord));

        // The four 06.1.1 §5 refusals, in the C2 order, before anything touches the database: a client key is
        // rejected before any value is looked at, then the kind, the checksum and the size. Each returns its own
        // 00 §9.2 code (AC1), so the caller never sees a generic request_invalid for a named refusal.
        if (command.ClientObjectKey is not null)
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.ObjectKeyNotAllowed);
        }

        if (!ArtifactKind.IsKnown(command.Kind))
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.KindUnknown);
        }

        if (ArtifactKind.IsRequirement(command.Kind))
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.InputKindNotProducible);
        }

        if (!ArtifactShape.IsChecksum(command.Checksum))
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.ChecksumInvalid);
        }

        if (command.DeclaredBytes <= 0)
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.SizeOutOfRange);
        }

        // org_id and project_id come from the tenant transaction, never from the command (00 §5.4.1, T3).
        var scope = scopes.Require();
        if (scope.ProjectId is not { } projectId)
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.ProjectRequired);
        }

        var minted = await minter.MintAsync(
            scope.OrgId,
            projectId,
            command.RunId,
            command.ExecutionKey,
            command.AttemptNo,
            command.Kind,
            command.MediaType,
            command.DeclaredBytes,
            command.Checksum,
            command.OwnerCredentialId,
            cancellationToken).ConfigureAwait(false);
        if (!minted.IsSuccess)
        {
            return Result.Failure<ArtifactRecord>(minted.Error!);
        }

        var record = minted.Value!;
        audit.Describe(new AuditObject("artifact", record.ArtifactId.ToString("D")));

        return Result.Success(record, 201);
    }
}

/// <summary>
/// The mint core of 06.1.1-T2, shared by <see cref="CreateArtifactRecordHandler"/> and 06.1.2's
/// <c>RequestArtifactUploadUrlHandler</c>. A nested <c>IMediator.Send</c> is impossible — a second tenant scope
/// throws (<c>NpgsqlTenantScopeFactory</c>) — so the two handlers call this service instead, and each describes
/// its own single audit entry, so exactly one audit row is written per request.
/// <para>
/// It is the one choke point of every artifact insert, so it refuses a run that is not visible, belongs to another
/// project (the database key is <c>(org_id, run_id)</c> only), sits in a deleting project or lacks the planned key. It then
/// resolves <c>default_sensitivity</c> from <c>artifact_kind_policy</c> with the
/// <see cref="ArtifactSensitivity.ForKind"/> fallback, mints the server-chosen final key, and inserts the row in
/// state <c>pending_upload</c> with <c>scan_state</c> <c>pending</c>, no attempt and the declared size persisted
/// (06.1.2-T2 compares it at <c>complete</c>). The caller has already validated the shape.
/// </para>
/// </summary>
internal sealed class ArtifactMinter(
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    IRunPlanReader runs)
{
    /// <summary>The <c>project.state</c> that refuses a new artifact (migration 0005, 06.4.4 AC2).</summary>
    private const string ProjectDeleted = "deleted";

    /// <summary>
    /// Mints one artifact row for the ambient tenant scope; returns its id, final key and state, or
    /// <see cref="EvidenceErrors.RunNotFound"/> / <see cref="EvidenceErrors.ArtifactRunProjectMismatch"/>.
    /// <paramref name="sensitivity"/> lets a caller that already read the kind policy (06.1.2's upload-url
    /// handler) pass its <c>default_sensitivity</c> in, so the row is not read twice; when it is null the policy is
    /// read here. <paramref name="knownRun"/> must be the <c>FindAsync</c> answer for this same run id and
    /// execution key; it lets a caller that already read the run skip a second read, and its project is still
    /// compared here. <paramref name="ownerCredentialId"/> is the stable ingest-token id that may later complete
    /// or reject the upload; new mints require it, while legacy ownerless rows remain readable.
    /// </summary>
    public async ValueTask<Result<ArtifactRecord>> MintAsync(
        Guid orgId,
        Guid projectId,
        Guid runId,
        string executionKey,
        int attemptNo,
        string kind,
        string mediaType,
        long declaredBytes,
        string checksum,
        string? ownerCredentialId,
        CancellationToken cancellationToken,
        string? sensitivity = null,
        RunPlanLookup? knownRun = null)
    {
        if (ArtifactKind.IsRequirement(kind))
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.InputKindNotProducible);
        }

        if (string.IsNullOrEmpty(ownerCredentialId))
        {
            return Result.Failure<ArtifactRecord>(Error.Invalid("An artifact owner credential is required."));
        }

        var run = knownRun
            ?? await runs.FindAsync(runId, executionKey, cancellationToken).ConfigureAwait(false);
        if (RunRefusal(run, projectId) is { } refusal)
        {
            return Result.Failure<ArtifactRecord>(refusal);
        }

        await using var context = contexts.Create();

        var resolved = await SensitivityAsync(context, orgId, projectId, kind, sensitivity, cancellationToken)
            .ConfigureAwait(false);
        var artifactId = Guid.CreateVersion7();
        var objectKey = ArtifactKeyMinter.Mint(orgId, projectId, runId, executionKey, attemptNo, artifactId);

        await context.Artifacts.AddAsync(
            new Artifact(
                artifactId,
                orgId,
                projectId,
                runId,
                executionKey,
                attemptNo,
                kind,
                objectKey,
                mediaType,
                checksum,
                resolved,
                bytes: declaredBytes,
                scanState: ArtifactScanState.Pending,
                state: ArtifactState.PendingUpload,
                ownerCredentialId: ownerCredentialId),
            cancellationToken).ConfigureAwait(false);

        // A UUIDv7 collision would repeat the id and therefore the key: a bug, not a client conflict, so the
        // unique violation is left to surface as an infrastructure fault rather than masked as a 409.
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Result.Success(new ArtifactRecord(artifactId, objectKey, ArtifactState.PendingUpload, resolved));
    }

    /// <summary>
    /// What a new artifact is stored with: the caller's value, else the project row's, else the kind's. Floored
    /// last, because every run-bound insert passes here whatever its caller resolved.
    /// </summary>
    private static async ValueTask<string> SensitivityAsync(
        EvidenceDbContext context,
        Guid orgId,
        Guid projectId,
        string kind,
        string? requested,
        CancellationToken cancellationToken) =>
        ArtifactSensitivity.Floor(
            kind,
            requested ?? await context.KindPolicies
                .Where(policy => policy.OrgId == orgId && policy.ProjectId == projectId && policy.Kind == kind)
                .Select(policy => policy.DefaultSensitivity)
                .SingleOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false)
                ?? ArtifactSensitivity.ForKind(kind));

    /// <summary>
    /// Mints one requirement-input artifact for the project the route names: no run, execution key or attempt, the
    /// final key <see cref="ArtifactKeyMinter.Input"/> mints for the input shape, and the owner recorded as the
    /// member <c>user:&lt;userId&gt;</c> so only that member can complete it. The caller has already checked the
    /// kind (one of the two requirement kinds), the kind policy's media-type allowlist and the size cap; the
    /// resolved <paramref name="sensitivity"/> is stored as given.
    /// </summary>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The project the route names.</param>
    /// <param name="kind">One of the two requirement-input kinds.</param>
    /// <param name="mediaType">The declared, policy-accepted media type.</param>
    /// <param name="declaredBytes">The declared size, compared with the stored object at completion.</param>
    /// <param name="checksum">The declared <c>sha256:&lt;64 lowercase hex&gt;</c> checksum.</param>
    /// <param name="fileName">The cleaned file name, or null.</param>
    /// <param name="owner">The member owner, <c>user:&lt;userId&gt;</c>.</param>
    /// <param name="sensitivity">The sensitivity the kind policy resolved.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    public async ValueTask<Result<ArtifactRecord>> MintInputAsync(
        Guid orgId,
        Guid projectId,
        string kind,
        string mediaType,
        long declaredBytes,
        string checksum,
        string? fileName,
        string owner,
        string sensitivity,
        CancellationToken cancellationToken)
    {
        if (!ArtifactKind.IsRequirement(kind))
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.InputKindNotProducible);
        }

        var artifactId = Guid.CreateVersion7();
        var objectKey = ArtifactKeyMinter.Input(orgId, projectId, artifactId);

        await using var context = contexts.Create();
        await context.Artifacts.AddAsync(
            Artifact.CreateInput(
                artifactId,
                orgId,
                projectId,
                kind,
                objectKey,
                mediaType,
                declaredBytes,
                checksum,
                sensitivity,
                fileName,
                owner),
            cancellationToken).ConfigureAwait(false);

        // A UUIDv7 collision would repeat the id and therefore the key: a bug, not a client conflict, so the
        // unique violation is left to surface as an infrastructure fault rather than masked as a 409.
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Result.Success(new ArtifactRecord(artifactId, objectKey, ArtifactState.PendingUpload, sensitivity));
    }

    /// <summary>
    /// Mints one manual result file for a run case of an open manual run: no CI run, execution key or attempt, and
    /// the key in the same run-less form an input uses so the store's promotion and staging paths stay one pipeline.
    /// The caller holds the run lock and has resolved the kind policy.
    /// </summary>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The project of the run.</param>
    /// <param name="manualRunId">The open manual run.</param>
    /// <param name="manualRunCaseId">The run case the file belongs to.</param>
    /// <param name="kind">One of <see cref="ArtifactKind.ManualEvidenceKinds"/>.</param>
    /// <param name="mediaType">The declared, policy-accepted media type.</param>
    /// <param name="declaredBytes">The declared size.</param>
    /// <param name="checksum">The declared checksum.</param>
    /// <param name="fileName">The cleaned file name, or null.</param>
    /// <param name="owner">The member owner, <c>user:&lt;userId&gt;</c>.</param>
    /// <param name="sensitivity">The sensitivity the kind policy resolved.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    public async ValueTask<Result<ArtifactRecord>> MintManualAsync(
        Guid orgId,
        Guid projectId,
        Guid manualRunId,
        Guid manualRunCaseId,
        string kind,
        string mediaType,
        long declaredBytes,
        string checksum,
        string? fileName,
        string owner,
        string sensitivity,
        CancellationToken cancellationToken)
    {
        if (!ArtifactKind.IsManualEvidence(kind))
        {
            return Result.Failure<ArtifactRecord>(EvidenceErrors.KindUnknown);
        }

        var artifactId = Guid.CreateVersion7();
        var objectKey = ArtifactKeyMinter.Input(orgId, projectId, artifactId);

        await using var context = contexts.Create();
        await context.Artifacts.AddAsync(
            Artifact.CreateManual(
                artifactId,
                orgId,
                projectId,
                manualRunId,
                manualRunCaseId,
                kind,
                objectKey,
                mediaType,
                declaredBytes,
                checksum,
                sensitivity,
                fileName,
                owner),
            cancellationToken).ConfigureAwait(false);

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Result.Success(new ArtifactRecord(artifactId, objectKey, ArtifactState.PendingUpload, sensitivity));
    }

    /// <summary>
    /// Mints one page file of a generated script: no run, the script key and <c>sensitive</c>. The caller has checked
    /// the script, its steps and the kind policy; the database refuses a retired script and the file over the cap in
    /// this insert's own transaction.
    /// </summary>
    /// <param name="artifact">The row's identity and owner.</param>
    /// <param name="cancellationToken">Cancels the insert.</param>
    public async ValueTask<Result<ArtifactRecord>> MintScriptFileAsync(
        ScriptFileMint artifact,
        CancellationToken cancellationToken)
    {
        var artifactId = Guid.CreateVersion7();
        var objectKey = ArtifactKeyMinter.Script(artifact.OrgId, artifact.ProjectId, artifact.ScriptId, artifactId);

        await using var context = contexts.Create();
        await context.Artifacts.AddAsync(
            Artifact.CreateScriptFile(
                artifactId,
                artifact.OrgId,
                artifact.ProjectId,
                artifact.ScriptId,
                artifact.StepNos,
                artifact.Kind,
                objectKey,
                artifact.MediaType,
                artifact.DeclaredBytes,
                artifact.Checksum,
                artifact.Owner),
            cancellationToken).ConfigureAwait(false);

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.CheckViolation,
            ConstraintName: "artifact_script_retired" or "artifact_script_file_limit",
        } refused)
        {
            return Result.Failure<ArtifactRecord>(refused.ConstraintName == "artifact_script_retired"
                ? EvidenceErrors.ScriptRetired
                : EvidenceErrors.ScriptFileLimit);
        }

        return Result.Success(new ArtifactRecord(
            artifactId, objectKey, ArtifactState.PendingUpload, ArtifactSensitivity.Sensitive));
    }

    /// <summary>
    /// The refusal for a run this caller may not attach an artifact to, or null. Upload-url calls the two parts
    /// at its own points in its order (the policy answers sit between them); the minter applies both, so both
    /// paths refuse the same run states (kind policy and slot binding stay in the upload-url handler).
    /// </summary>
    private static Error? RunRefusal(RunPlanLookup? run, Guid projectId) =>
        run is null ? EvidenceErrors.RunNotFound
        : run.ProjectId != projectId ? EvidenceErrors.ArtifactRunProjectMismatch
        : DeletingRefusal(run) ?? PlanRefusal(run);

    /// <summary>A project in the <c>deleted</c> state takes no new artifact.</summary>
    internal static Error? DeletingRefusal(RunPlanLookup run) =>
        string.Equals(run.ProjectState, ProjectDeleted, StringComparison.Ordinal)
            ? EvidenceErrors.ProjectDeleting
            : null;

    /// <summary>
    /// The <c>(execution_key, attempt_no)</c> must be planned; <c>planned_execution</c> has no attempt column, so
    /// only the key's membership is checked.
    /// </summary>
    internal static Error? PlanRefusal(RunPlanLookup run) =>
        run.Planned ? null : EvidenceErrors.UnknownExecutionKey;
}
