using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The task types 06.1.2's <c>complete</c> hands to the background through the outbox (00 §5.3 C7, T19/T86): the
/// async masking scan of a <c>ready</c> artifact, the delete of the <c>pending/</c> staging object and — when
/// out-of-process parsing is composed — the parse of a raw report (06.3.6-T1.4). Every name is the wire contract's
/// (<c>task.task_type</c>, 06.1.2 §5); the consumer only claims the types a registered handler declares, so an
/// undeployed handler leaves its rows <c>queued</c> instead of dead-lettering them.
/// </summary>
internal static class EvidenceTaskTypes
{
    /// <summary>Masking scan of a <c>ready</c> artifact; its handler is 06.2.3-T1.</summary>
    public const string SecretScan = "artifact_secret_scan";

    /// <summary>Deletes the staging object after the completion committed; handled by <see cref="ArtifactStagingDeleteTaskHandler"/>.</summary>
    public const string StagingDelete = "artifact_staging_delete";

    /// <summary>
    /// Parses one <c>raw_report</c> artifact in the resource-limited child (06.3.6 §5, T1.4); handled by
    /// <c>ParseArtifactTaskHandler</c>, which only the Worker composes and only with
    /// <c>EVIDGATE__PARSE__OUTOFPROCESS</c> on.
    /// </summary>
    public const string Parse = "artifact_parse";

    /// <summary>
    /// Maps one stored <c>raw_report</c> artifact to <c>test.finished</c> events under the parser its producer kind
    /// registers; handled by <see cref="ParseRawReportHandler"/>, which writes events rather than a verdict.
    /// </summary>
    public const string ReportParse = "raw_report_parse";
}

/// <summary>
/// The verdict of the storage verification T86 steps 2-4 describes (06.1.2 §5): what the store reported about the
/// object, derived by <see cref="ArtifactCompletionVerifier"/> from server-side facts only — the route has no body,
/// so nothing here is request input. <see cref="Verified"/> decides which member carries the outcome: a verified
/// verdict the length the store reported, a rejected one the reason code the writer persists.
/// </summary>
/// <param name="Verified">True when the object matched the declared size and checksum and was promoted to the final key.</param>
/// <param name="VerifiedBytes">The stored length the <c>HEAD</c> reported; <c>null</c> on a rejection.</param>
/// <param name="FailureCode">One of the <see cref="ArtifactFailureCode"/> reasons; <c>null</c> when verified.</param>
internal sealed record ArtifactCompletionVerdict(bool Verified, long? VerifiedBytes, string? FailureCode)
{
    /// <summary>The object matched and now sits at the final key (or already did, on the T86 retry path).</summary>
    /// <param name="verifiedBytes">The stored length the store reported for the object it verified.</param>
    public static ArtifactCompletionVerdict Accept(long? verifiedBytes) => new(true, verifiedBytes, null);

    /// <summary>
    /// The object did not match the declared facts, or is absent. <paramref name="failureCode"/> is <c>null</c>
    /// only when the verdict mirrors an already-<c>rejected</c> row that carries no code (the row is returned
    /// unchanged, so nothing is written).
    /// </summary>
    /// <param name="failureCode">One of the <see cref="ArtifactFailureCode"/> reasons.</param>
    public static ArtifactCompletionVerdict Reject(string? failureCode) => new(false, null, failureCode);
}

/// <summary>
/// Complete one presigned upload (06.1.2 §5, <c>POST /v1/artifacts/{a}/complete</c>): the writer half of T86. The
/// endpoint's <see cref="ArtifactCompletionVerifier"/> already read the row, <c>HEAD</c>ed the object and promoted
/// it — all with no transaction open (00 §5.7 P5) — so this command only commits the verdict inside the C2 tenant
/// transaction: guard the state, write <c>ready</c> with the verified size, <c>scan_state=pending</c> and the outbox
/// rows, or <c>rejected</c> with its reason code and no outbox rows. <c>org_id</c> and <c>project_id</c> are
/// never command members — they come from the tenant transaction (00 §5.4.1, T3).
/// <para>
/// The verdict is part of the idempotency hash (the store canonicalises the serialized command), so a replay must
/// derive the identical one: a row already <c>ready</c> or <c>rejected</c> yields the stored outcome, which is why
/// the same <c>Idempotency-Key</c> replays instead of conflicting. <paramref name="CredentialId"/> is the caller's
/// token identity, carried so the hash binds the key to it: another principal replaying the key is 409
/// <c>idempotency_conflict</c>, never the first caller's response (T1 decision 11, security review F3).
/// </para>
/// </summary>
/// <param name="ArtifactId">The artifact the route addressed.</param>
/// <param name="Verdict">The server-derived storage verdict.</param>
/// <param name="CredentialId">The caller's stable credential id, or <c>null</c> when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header (T92).</param>
internal sealed record CompleteArtifactUpload(
    Guid ArtifactId,
    ArtifactCompletionVerdict Verdict,
    string? CredentialId,
    string IdempotencyKey) : ICommand<Result<CompleteResponse>>, IIdempotentCommand;

/// <summary>
/// Shape validation of <see cref="CompleteArtifactUpload"/> (C2 stage 2, before the tenant transaction): the route
/// carries no body and every other member is server-derived (the verdict) or a header the idempotency stage
/// validates (the <c>Idempotency-Key</c>), so the addressed artifact id is the one shape this stage owns. The
/// route constraint already refuses a non-UUID path segment; an all-zero id would be a client error.
/// </summary>
internal sealed class CompleteArtifactUploadValidator : AbstractValidator<CompleteArtifactUpload>
{
    /// <summary>Builds the rules.</summary>
    public CompleteArtifactUploadValidator()
    {
        RuleFor(command => command.ArtifactId)
            .NotEmpty()
            .WithErrorCode("required");
    }
}

/// <summary>
/// Handler of <see cref="CompleteArtifactUpload"/> (06.1.2 §5, T86 step 5): asks the shared
/// <see cref="ArtifactCompletionWriter"/> to commit the verdict for a run-bound artifact of the caller's token and
/// records the one <c>artifact.complete</c> audit entry of the outcome. A stored outcome (a replay or the loser of
/// two concurrent completions) still names the artifact, as the authorization stage records the attempt; the
/// writer decides the transitions, the project guard and the outbox rows in one commit (C7).
/// </summary>
/// <param name="writer">The shared completion commit.</param>
/// <param name="audit">The trail the completed command is recorded on.</param>
/// <param name="principals">The resolved caller, so an agent's job and lease are gated inside the writer transaction too.</param>
[AuditedAction("artifact.complete")]
[Permission(Permissions.Artifact.Write)]
internal sealed class CompleteArtifactUploadHandler(
    ArtifactCompletionWriter writer,
    IAuditTrail audit,
    IRequestPrincipalAccessor principals)
    : ICommandHandler<CompleteArtifactUpload, Result<CompleteResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CompleteResponse>> Handle(CompleteArtifactUpload command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(CompleteArtifactUpload));

        var commit = await writer.WriteAsync(
            new ArtifactCompletionWrite(
                command.ArtifactId,
                command.Verdict,
                ArtifactCompletionRow.RunBound,
                command.CredentialId,
                AgentIdentityId: AgentCaller.IdentityId(principals.Current)),
            cancellationToken).ConfigureAwait(false);

        if (commit.Result.IsSuccess)
        {
            // Naming the artifact keeps the audit row actionable instead of leaving its subject null.
            audit.Describe(new AuditObject("artifact", command.ArtifactId.ToString("D")));
        }

        return commit.Result;
    }
}
