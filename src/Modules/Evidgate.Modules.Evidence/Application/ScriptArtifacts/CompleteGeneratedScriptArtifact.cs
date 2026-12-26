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

namespace Evidgate.Modules.Evidence.Application.ScriptArtifacts;

/// <summary>Who may upload a generated script's page file: a signed-in member or a project API token.</summary>
internal static class ScriptArtifactCaller
{
    /// <summary>The identity the file is recorded under, or null for any other kind of caller.</summary>
    /// <param name="principal">The request's principal.</param>
    /// <param name="userId">The signed-in member's user id, or null for a token.</param>
    /// <param name="credentialId">The caller's credential id.</param>
    public static string? Owner(IRequestPrincipal? principal, Guid? userId, string? credentialId) =>
        principal?.Kind is PrincipalKind.Member or PrincipalKind.ApiToken
            ? ArtifactOwnership.ScriptOwner(userId, credentialId)
            : null;
}

/// <summary>
/// Complete one page file upload of a generated script
/// (<c>POST /v1/projects/{p}/generated-scripts/{s}/artifacts/{a}/complete</c>): the endpoint's
/// <see cref="ArtifactCompletionVerifier"/> already derived <paramref name="Verdict"/> from the storage facts, and
/// this command commits it through the shared <see cref="ArtifactCompletionWriter"/> for the file of that script
/// owned by the caller. A stored outcome records no second audit row.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ScriptId">The generated script from the route.</param>
/// <param name="ArtifactId">The artifact the route addressed.</param>
/// <param name="Verdict">The server-derived storage verdict.</param>
/// <param name="UserId">The signed-in member's user id, or null when the caller is not a member.</param>
/// <param name="CredentialId">The caller's authenticated credential id, or null when it has none.</param>
/// <param name="IdempotencyKey">The required <c>Idempotency-Key</c> header.</param>
internal sealed record CompleteGeneratedScriptArtifact(
    Guid ProjectId,
    Guid ScriptId,
    Guid ArtifactId,
    ArtifactCompletionVerdict Verdict,
    Guid? UserId,
    string? CredentialId,
    string IdempotencyKey)
    : ICommand<Result<CompleteResponse>>, IIdempotentCommand;

/// <summary>Shape validation of <see cref="CompleteGeneratedScriptArtifact"/> before the tenant transaction.</summary>
internal sealed class CompleteGeneratedScriptArtifactValidator : AbstractValidator<CompleteGeneratedScriptArtifact>
{
    /// <summary>Builds the rules.</summary>
    public CompleteGeneratedScriptArtifactValidator()
    {
        RuleFor(command => command.ScriptId)
            .NotEmpty()
            .WithErrorCode("required");

        RuleFor(command => command.ArtifactId)
            .NotEmpty()
            .WithErrorCode("required");
    }
}

/// <summary>Handler of <see cref="CompleteGeneratedScriptArtifact"/>.</summary>
[AuditedAction("artifact.complete")]
[Permission(Permissions.Script.Generate)]
internal sealed class CompleteGeneratedScriptArtifactHandler(
    ArtifactCompletionWriter writer,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IAuditTrail audit)
    : ICommandHandler<CompleteGeneratedScriptArtifact, Result<CompleteResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<CompleteResponse>> Handle(
        CompleteGeneratedScriptArtifact command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Evidence, nameof(CompleteGeneratedScriptArtifact));

        if (ScriptArtifactCaller.Owner(principals.Current, command.UserId, command.CredentialId) is not { } owner)
        {
            return Result.Failure<CompleteResponse>(EvidenceErrors.MemberOrTokenRequired);
        }

        if (EvidenceProjectScope.Project(command.ProjectId, principals.Current?.ProjectScope, scopes.Require().ProjectId) is { } mismatch)
        {
            return Result.Failure<CompleteResponse>(mismatch);
        }

        var commit = await writer
            .WriteAsync(
                new ArtifactCompletionWrite(
                    command.ArtifactId,
                    command.Verdict,
                    ArtifactCompletionRow.GeneratedScript,
                    owner,
                    RouteProjectId: command.ProjectId,
                    GeneratedScriptId: command.ScriptId),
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
