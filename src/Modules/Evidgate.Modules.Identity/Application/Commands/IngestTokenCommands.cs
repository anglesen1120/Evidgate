using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Application;
using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using FluentValidation;
using Mediator;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace Evidgate.Modules.Identity.Application.Commands;

/// <summary>
/// The scope menu of a project ingest token: the <c>ci_producer</c> set, so an exchange can read the decision of its
/// project's runs, a suite revision's execution plan, and — when the token was created with them — register cases
/// and suites.
/// </summary>
internal static class IngestTokenScopes
{
    /// <summary>The five scopes a token created without naming scopes carries.</summary>
    public static readonly IReadOnlyList<string> Default =
    [
        Permissions.Artifact.Write,
        Permissions.Decision.Read,
        Permissions.Event.Write,
        Permissions.Run.Create,
        Permissions.Suite.PlanRead,
    ];

    /// <summary>The catalog-write scopes that are opt-in: named at create and only by a caller who holds them.</summary>
    public static readonly IReadOnlyList<string> OptIn =
    [
        Permissions.Case.Write,
        Permissions.Suite.Write,
    ];

    /// <summary>The whole menu a token may name; <c>ingest_token_scopes_check</c> pins the same seven codes.</summary>
    public static readonly IReadOnlyList<string> Allowed = [.. Default, .. OptIn];

    /// <summary>
    /// The refusal when the caller does not hold every opt-in scope <paramref name="scopes"/> carries, or null when
    /// it may carry them all.
    /// </summary>
    internal static async ValueTask<Error?> CatalogEscalationAsync(
        ICallerPermissionSet permissions,
        Guid orgId,
        IRequestPrincipal? caller,
        IEnumerable<string> scopes,
        CancellationToken cancellationToken)
    {
        var missing = await SelfEscalation.MissingAsync(
            permissions,
            orgId,
            caller,
            scopes.Where(scope => OptIn.Contains(scope)),
            cancellationToken).ConfigureAwait(false);

        return missing.Count == 0 ? null : ApiTokenErrors.Escalation;
    }
}

/// <summary>
/// <c>POST /v1/projects/{p}/ingest-tokens</c> (02.4.2 AC1). Like binding creation it is NOT run through the
/// response-replay store: the response carries the plaintext secret, which must never be persisted (S3). A retried
/// create makes a second token, which the admin can revoke.
/// </summary>
internal sealed record CreateIngestTokenCommand(
    Guid ProjectId,
    string Name,
    IReadOnlyList<string>? Scopes,
    DateTimeOffset? ExpiresAt)
    : ICommand<Result<IngestTokenCreatedResponse>>;

internal sealed class CreateIngestTokenCommandValidator : AbstractValidator<CreateIngestTokenCommand>
{
    public CreateIngestTokenCommandValidator()
    {
        RuleFor(command => command.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name) && name.Length <= 128 && !name.Any(char.IsControl))
            .WithErrorCode("invalid");
        When(command => command.Scopes is not null, () =>
            RuleFor(command => command.Scopes)
                .Must(scopes => scopes is { Count: > 0 } && scopes.Count <= IngestTokenScopes.Allowed.Count
                    && scopes.All(scope => IngestTokenScopes.Allowed.Contains(scope))
                    && scopes.Distinct().Count() == scopes.Count)
                .WithErrorCode("invalid"));
    }
}

[Permission(Permissions.IngestToken.Write)]
[AuditedAction("ingest_token.create")]
internal sealed class CreateIngestTokenCommandHandler(
    ITenantDbContextFactory<IdentityDbContext> contexts,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    ICallerPermissionSet callerPermissions,
    CiSecrets secrets,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<CreateIngestTokenCommand, Result<IngestTokenCreatedResponse>>
{
    public async ValueTask<Result<IngestTokenCreatedResponse>> Handle(
        CreateIngestTokenCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(CreateIngestTokenCommand));

        if (!secrets.CanHash)
        {
            return Result.Failure<IngestTokenCreatedResponse>(CiErrors.NotConfigured);
        }

        var now = clock.GetUtcNow();
        if (command.ExpiresAt is { } expires && expires <= now)
        {
            return Result.Failure<IngestTokenCreatedResponse>(Error.Invalid(
                "expires_at must be in the future", [new ErrorDetail("expires_at", "past")]));
        }

        var orgId = scopes.Require().OrgId;
        var requestedScopes = command.Scopes ?? IngestTokenScopes.Default;
        if (await IngestTokenScopes.CatalogEscalationAsync(
                callerPermissions,
                orgId,
                principals.Current,
                requestedScopes,
                cancellationToken).ConfigureAwait(false) is { } escalation)
        {
            return Result.Failure<IngestTokenCreatedResponse>(escalation);
        }

        var (generated, entity) = NewToken(command.ProjectId, orgId, command.Name, requestedScopes, command.ExpiresAt, principals.Current?.UserId);

        await using var context = contexts.Create();
        await context.IngestTokens.AddAsync(entity, cancellationToken).ConfigureAwait(false);

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (PgErrors.IsForeignKey(exception))
        {
            return Result.Failure<IngestTokenCreatedResponse>(Error.NotFound("no such project is visible to this tenant"));
        }

        audit.Describe(new AuditObject("ingest_token", entity.Id.ToString("D"), ProjectId: entity.ProjectId));

        return Result.Success(new IngestTokenCreatedResponse(entity.ToView(now), generated.Full, OverlapEndsAt: null), status: 201);
    }

    private (IngestTokenFormat.Generated Generated, IngestToken Entity) NewToken(
        Guid projectId,
        Guid orgId,
        string name,
        IReadOnlyList<string> requestedScopes,
        DateTimeOffset? expiresAt,
        Guid? createdBy)
    {
        var generated = IngestTokenFormat.Generate();
        var (version, hash) = secrets.HashCurrent(CiSecrets.Bytes(generated.Secret));

        return (generated, new IngestToken
        {
            Id = Guid.CreateVersion7(),
            OrgId = orgId,
            ProjectId = projectId,
            Name = name.Trim(),
            Prefix = generated.Prefix,
            TokenHmac = hash,
            PepperVersion = version,
            Scopes = [.. requestedScopes],
            ExpiresAt = expiresAt,
            CreatedBy = createdBy,
        });
    }
}

/// <summary>
/// <c>POST /v1/ingest-tokens/{t}/rotate</c> (02.4.2 AC3): mints a successor; the old token keeps verifying for the
/// overlap window (24 h, D-A5) and then expires. Not response-replayed, for the same reason as create.
/// </summary>
internal sealed record RotateIngestTokenCommand(Guid TokenId) : ICommand<Result<IngestTokenCreatedResponse>>;

[Permission(Permissions.IngestToken.Write)]
[AuditedAction("ingest_token.rotate")]
internal sealed class RotateIngestTokenCommandHandler(
    ITenantDbContextFactory<IdentityDbContext> contexts,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    ICallerPermissionSet callerPermissions,
    CiSecrets secrets,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<RotateIngestTokenCommand, Result<IngestTokenCreatedResponse>>
{
    /// <summary>How long the previous token keeps verifying after a rotation (DECISIONS §8.1 D-A5).</summary>
    internal static readonly TimeSpan Overlap = TimeSpan.FromHours(24);

    public async ValueTask<Result<IngestTokenCreatedResponse>> Handle(
        RotateIngestTokenCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(RotateIngestTokenCommand));

        if (!secrets.CanHash)
        {
            return Result.Failure<IngestTokenCreatedResponse>(CiErrors.NotConfigured);
        }

        var now = clock.GetUtcNow();
        await using var context = contexts.Create();
        var old = await context.IngestTokens
            .SingleOrDefaultAsync(row => row.Id == command.TokenId, cancellationToken)
            .ConfigureAwait(false);

        if (old is null)
        {
            return Result.Failure<IngestTokenCreatedResponse>(Error.NotFound("no ingest token with that id is visible to this tenant"));
        }

        switch (old.StatusAt(now))
        {
            case "revoked":
                return Result.Failure<IngestTokenCreatedResponse>(Error.Conflict(ApiErrorCode.TokenRevoked, "a revoked token cannot be rotated"));
            case "rotated" or "expired":
                return Result.Failure<IngestTokenCreatedResponse>(Error.Conflict(
                    ApiErrorCode.InvalidTransition, "only an active token can be rotated"));
        }

        var orgId = scopes.Require().OrgId;
        if (await IngestTokenScopes.CatalogEscalationAsync(
                callerPermissions,
                orgId,
                principals.Current,
                old.Scopes,
                cancellationToken).ConfigureAwait(false) is { } escalation)
        {
            return Result.Failure<IngestTokenCreatedResponse>(escalation);
        }

        var generated = IngestTokenFormat.Generate();
        var (version, hash) = secrets.HashCurrent(CiSecrets.Bytes(generated.Secret));
        var successor = new IngestToken
        {
            Id = Guid.CreateVersion7(),
            OrgId = orgId,
            ProjectId = old.ProjectId,
            Name = old.Name,
            Prefix = generated.Prefix,
            TokenHmac = hash,
            PepperVersion = version,
            Scopes = old.Scopes,
            ExpiresAt = old.ExpiresAt,
            CreatedBy = principals.Current?.UserId,
        };

        var overlapEnds = now + Overlap;
        await context.IngestTokens.AddAsync(successor, cancellationToken).ConfigureAwait(false);

        try
        {
            // The successor first: the old row's composite foreign key points at it, and EF does not model that
            // relation, so one SaveChanges could order the UPDATE before the INSERT.
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            old.RotatedToId = successor.Id;
            old.OverlapEndsAt = overlapEnds;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<IngestTokenCreatedResponse>(Error.PreconditionFailed("the token changed; retry"));
        }

        audit.Describe(new AuditObject("ingest_token", old.Id.ToString("D"), ProjectId: old.ProjectId));

        return Result.Success(new IngestTokenCreatedResponse(successor.ToView(now), generated.Full, overlapEnds));
    }
}

/// <summary>
/// <c>DELETE /v1/ingest-tokens/{t}</c> (02.4.2 AC4): revocation is immediate. A token that was rotated cannot also be
/// revoked (a table check), so revoking it ends its overlap window now.
/// </summary>
internal sealed record RevokeIngestTokenCommand(Guid TokenId, string IdempotencyKey)
    : ICommand<Result>, IIdempotentCommand;

[Permission(Permissions.IngestToken.Write)]
[AuditedAction("ingest_token.revoke")]
internal sealed class RevokeIngestTokenCommandHandler(
    ITenantDbContextFactory<IdentityDbContext> contexts,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<RevokeIngestTokenCommand, Result>
{
    public async ValueTask<Result> Handle(RevokeIngestTokenCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(RevokeIngestTokenCommand));

        var now = clock.GetUtcNow();
        await using var context = contexts.Create();
        var token = await context.IngestTokens
            .SingleOrDefaultAsync(row => row.Id == command.TokenId, cancellationToken)
            .ConfigureAwait(false);

        if (token is null)
        {
            return Result.Failure(Error.NotFound("no ingest token with that id is visible to this tenant"));
        }

        if (token.RevokedAt is not null || (token.RotatedToId is not null && token.OverlapEndsAt <= now))
        {
            audit.Suppress();

            return Result.Success(StatusCodes.Status204NoContent);
        }

        if (token.RotatedToId is not null)
        {
            token.OverlapEndsAt = now;
        }
        else
        {
            token.RevokedAt = now;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Error.PreconditionFailed("the token changed; retry"));
        }

        audit.Describe(new AuditObject("ingest_token", token.Id.ToString("D"), ProjectId: token.ProjectId));

        return Result.Success(StatusCodes.Status204NoContent);
    }
}
