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
using Evidgate.Modules.Evidence.Endpoints;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.ManualEvidence;

/// <summary>
/// Complete one manual result file upload (<c>POST /v1/manual-runs/{r}/cases/{c}/files/{a}/complete</c>): the
/// endpoint's <see cref="ArtifactCompletionVerifier"/> already derived <paramref name="Verdict"/> from the storage
/// facts, and this command commits it through the shared <see cref="ArtifactCompletionWriter"/> for the project of
/// the open run case and the member who minted the upload. A stored outcome records no second audit row.
/// </summary>
/// <param name="ManualRunId">The manual run from the route.</param>
/// <param name="RunCaseId">The run case from the route.</param>
/// <param name="ArtifactId">The artifact the route addressed.</param>
/// <param name="Verdict">The server-derived storage verdict.</param>
/// <param name="UserId">The signed-in member's user id, or null when the caller is not a member.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header.</param>
internal sealed record CompleteManualEvidenceUpload(
    Guid ManualRunId,
    Guid RunCaseId,
    Guid ArtifactId,
    ArtifactCompletionVerdict Verdict,
    Guid? UserId,
    string? CredentialId,
    string IdempotencyKey)
    : ICommand<Result<CompleteResponse>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="CompleteManualEvidenceUpload"/> before the tenant transaction.</summary>
internal sealed class CompleteManualEvidenceUploadValidator : AbstractValidator<CompleteManualEvidenceUpload>
{
    /// <summary>Builds the rules.</summary>
    public CompleteManualEvidenceUploadValidator()
    {
        RuleFor(command => command.ManualRunId)
            .NotEmpty()
            .WithErrorCode("required");

        RuleFor(command => command.RunCaseId)
            .NotEmpty()
            .WithErrorCode("required");

        RuleFor(command => command.ArtifactId)
            .NotEmpty()
            .WithErrorCode("required");
    }
}

/// <summary>
/// Handler of <see cref="CompleteManualEvidenceUpload"/>: takes the run lock first (a closed run refuses with
/// 409 <c>manual_run_closed</c>), then commits the verdict through the shared writer for the member's own manual
/// result row of that run case and records one <c>artifact.complete</c> audit entry only when this call wrote the
/// outcome.
/// </summary>
[AuditedAction("artifact.complete")]
[Permission(Permissions.ManualRun.Write)]
internal sealed class CompleteManualEvidenceUploadHandler(
    ArtifactCompletionWriter writer,
    IManualRunUploadSlots slots,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IAuditTrail audit)
    : ICommandHandler<CompleteManualEvidenceUpload, Result<CompleteResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CompleteResponse>> Handle(
        CompleteManualEvidenceUpload command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(CompleteManualEvidenceUpload));

        if (command.UserId is not { } userId)
        {
            return Result.Failure<CompleteResponse>(EvidenceErrors.MemberRequired);
        }

        var scope = scopes.Require();
        var slot = await slots
            .LockOpenAsync(scope.OrgId, command.ManualRunId, command.RunCaseId, cancellationToken)
            .ConfigureAwait(false);
        if (!slot.IsSuccess)
        {
            return Result.Failure<CompleteResponse>(slot.Error!);
        }

        if (EvidenceProjectScope.Project(slot.Value.ProjectId, principals.Current?.ProjectScope, scope.ProjectId) is not null)
        {
            return Result.Failure<CompleteResponse>(EvidenceErrors.ArtifactNotFound);
        }

        var commit = await writer
            .WriteAsync(
                new ArtifactCompletionWrite(
                    command.ArtifactId,
                    command.Verdict,
                    ArtifactCompletionRow.ManualResult,
                    ArtifactOwnership.InputOwner(userId),
                    RouteProjectId: slot.Value.ProjectId,
                    ManualRunId: command.ManualRunId,
                    ManualRunCaseId: command.RunCaseId),
                cancellationToken)
            .ConfigureAwait(false);

        if (commit.Result.IsSuccess)
        {
            if (commit.Replay)
            {
                // A stored outcome (replay or concurrency loser) leaves the one audit row the winning call wrote.
                audit.Suppress();
            }
            else
            {
                audit.Describe(new AuditObject("artifact", command.ArtifactId.ToString("D")));
            }
        }

        return commit.Result;
    }
}
