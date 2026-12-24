using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using FluentValidation;
using Mediator;

namespace Evidgate.Modules.Evidence.Application.Inputs;

/// <summary>
/// Complete one requirement-input upload (<c>POST /v1/projects/{p}/authoring/inputs/{a}/complete</c>): the
/// endpoint's <see cref="ArtifactCompletionVerifier"/> already derived <paramref name="Verdict"/> from the storage
/// facts, and this command commits it through the same <see cref="ArtifactCompletionWriter"/> the producer route
/// uses, filtered to the route's project and to run-less requirement rows of the member who asked for the upload.
/// A stored outcome (a replay, or the loser of two concurrent completions) answers the stored state and records no
/// second audit row.
/// </summary>
/// <param name="ProjectId">The project from the route; the artifact must belong to it.</param>
/// <param name="ArtifactId">The artifact the route addressed.</param>
/// <param name="Verdict">The server-derived storage verdict.</param>
/// <param name="UserId">The signed-in member's user id, or null when the caller is not a member.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header.</param>
internal sealed record CompleteAuthoringInput(
    Guid ProjectId,
    Guid ArtifactId,
    ArtifactCompletionVerdict Verdict,
    Guid? UserId,
    string? CredentialId,
    string IdempotencyKey)
    : ICommand<Result<CompleteResponse>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="CompleteAuthoringInput"/> (C2 stage 2, before the tenant transaction).</summary>
internal sealed class CompleteAuthoringInputValidator : AbstractValidator<CompleteAuthoringInput>
{
    /// <summary>Builds the rules.</summary>
    public CompleteAuthoringInputValidator()
    {
        RuleFor(command => command.ProjectId)
            .NotEmpty()
            .WithErrorCode("required");

        RuleFor(command => command.ArtifactId)
            .NotEmpty()
            .WithErrorCode("required");
    }
}

/// <summary>
/// Handler of <see cref="CompleteAuthoringInput"/>: commits the verdict through <see cref="ArtifactCompletionWriter"/>
/// for the project the route names and the member's <c>user:&lt;userId&gt;</c> owner, then records one
/// <c>artifact.complete</c> audit entry only when this call wrote the outcome (a replay or a concurrency loser
/// suppresses the entry).
/// </summary>
[AuditedAction("artifact.complete")]
[Permission(Permissions.Authoring.Generate)]
internal sealed class CompleteAuthoringInputHandler(
    ArtifactCompletionWriter writer,
    IAuditTrail audit)
    : ICommandHandler<CompleteAuthoringInput, Result<CompleteResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CompleteResponse>> Handle(
        CompleteAuthoringInput command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(CompleteAuthoringInput));

        if (command.UserId is not { } userId)
        {
            return Result.Failure<CompleteResponse>(EvidenceErrors.MemberRequired);
        }

        var commit = await writer
            .WriteAsync(
                new ArtifactCompletionWrite(
                    command.ArtifactId,
                    command.Verdict,
                    ArtifactCompletionRow.RequirementInput,
                    ArtifactOwnership.InputOwner(userId),
                    command.ProjectId),
                cancellationToken)
            .ConfigureAwait(false);

        if (commit.Result.IsSuccess)
        {
            if (commit.Replay)
            {
                // A stored outcome (replay or the loser of two concurrent completions) leaves the one audit row the
                // winning call wrote; recording another would double-count the completion.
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
