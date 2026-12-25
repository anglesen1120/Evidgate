using System.Text;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Evidgate.Modules.Identity.Login;
using Mediator;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Application.Commands;

/// <summary>
/// <c>POST /v1/service-identities/{s}/rotate</c>: makes a successor identity in the same pool with a fresh key pair
/// and leaves the old key working for a bounded overlap. The idempotency record stores the answer without the bundle,
/// so a retried key returns the same new identity and never the private key.
/// </summary>
/// <param name="IdentityId">The identity from the route.</param>
/// <param name="OverlapMinutes">How long the old key keeps working: 0 to 4320, 1440 when absent.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>; the retried rotate replays the first answer.</param>
internal sealed record RotateServiceIdentityCommand(Guid IdentityId, int? OverlapMinutes, string IdempotencyKey)
    : ICommand<Result<RotatedServiceIdentityResult>>, IIdempotentCommand;

/// <summary>
/// The rotate handler's success value. <see cref="Bundle"/> is excluded from JSON because the idempotency behaviour
/// serializes this very value into the stored response, and <see cref="PrintMembers"/> never prints it.
/// </summary>
internal sealed record RotatedServiceIdentityResult
{
    public Guid Id { get; init; }

    public string Name { get; init; } = string.Empty;

    public Guid PoolId { get; init; }

    public DateTimeOffset ExpiresAt { get; init; }

    public Guid RotatedFromId { get; init; }

    public DateTimeOffset RotationEndsAt { get; init; }

    [JsonIgnore]
    public EnrolmentBundle? Bundle { get; init; }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Id = ").Append(Id);
        builder.Append(", Name = ").Append(Name);
        builder.Append(", PoolId = ").Append(PoolId);
        builder.Append(", ExpiresAt = ").Append(ExpiresAt);
        builder.Append(", RotatedFromId = ").Append(RotatedFromId);
        builder.Append(", RotationEndsAt = ").Append(RotationEndsAt);
        return true;
    }
}

/// <summary>Handler of <see cref="RotateServiceIdentityCommand"/>.</summary>
[Permission(Permissions.ServiceIdentity.Write)]
[AuditedAction("service_identity.rotate")]
internal sealed class RotateServiceIdentityCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    ICallerPermissionSet callerPermissions,
    CiSecrets secrets,
    IOptions<LoginOptions> login,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<RotateServiceIdentityCommand, Result<RotatedServiceIdentityResult>>
{
    private const int DefaultLifetimeDays = 90;

    private const int DefaultOverlapMinutes = 1440;

    private const int MaxOverlapMinutes = 4320;

    /// <inheritdoc />
    public async ValueTask<Result<RotatedServiceIdentityResult>> Handle(
        RotateServiceIdentityCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(RotateServiceIdentityCommand));

        if (secrets.SigningKey is null)
        {
            return Result.Failure<RotatedServiceIdentityResult>(ServiceIdentityErrors.NotConfigured);
        }

        var overlapMinutes = command.OverlapMinutes ?? DefaultOverlapMinutes;
        if (overlapMinutes is < 0 or > MaxOverlapMinutes)
        {
            return Result.Failure<RotatedServiceIdentityResult>(ServiceIdentityErrors.OverlapOutOfRange);
        }

        var orgId = scopes.Require().OrgId;
        if (await CreatorAsync(orgId, cancellationToken).ConfigureAwait(false) is not { } createdBy)
        {
            return Result.Failure<RotatedServiceIdentityResult>(ServiceIdentityErrors.NoMembership);
        }

        await db.ExecuteAsync(ServiceIdentitySql.LockCreates, new { org_id = orgId }, cancellationToken)
            .ConfigureAwait(false);

        var source = await ReadSourceAsync(orgId, command.IdentityId, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            return Result.Failure<RotatedServiceIdentityResult>(ServiceIdentityErrors.NotFound);
        }

        var now = clock.GetUtcNow();
        if (ServiceIdentityErrors.RotationRefusal(source.RevokedAt, source.RotatedToId, source.ExpiresAt, now) is { } refusal)
        {
            return Result.Failure<RotatedServiceIdentityResult>(refusal);
        }

        var rotationEndsAt = OverlapEnd(source, now, overlapMinutes);
        var (successorId, keys, failure) = await InsertAndRotateAsync(
            orgId, source, createdBy, now, rotationEndsAt, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return Result.Failure<RotatedServiceIdentityResult>(failure);
        }

        audit.Describe(new AuditObject(
            "service_identity",
            source.Id.ToString("D"),
            Metadata: new Dictionary<string, string> { ["rotated_to_id"] = successorId.ToString("D") }));

        return Result.Success(new RotatedServiceIdentityResult
        {
            Id = successorId,
            Name = source.Name,
            PoolId = source.PoolId,
            ExpiresAt = now.AddDays(DefaultLifetimeDays),
            RotatedFromId = source.Id,
            RotationEndsAt = rotationEndsAt,
            Bundle = BundleFor(source, successorId, keys),
        });
    }

    private async ValueTask<Guid?> CreatorAsync(Guid orgId, CancellationToken cancellationToken)
    {
        var caller = principals.Current;

        return caller is null
            ? null
            : (await callerPermissions.ResolveAsync(orgId, caller, cancellationToken).ConfigureAwait(false)).MembershipId;
    }

    private async ValueTask<RotateSource?> ReadSourceAsync(
        Guid orgId,
        Guid identityId,
        CancellationToken cancellationToken) =>
        await db.QuerySingleOrDefaultAsync<RotateSource>(
            ServiceIdentitySql.RotateSource,
            new { org_id = orgId, id = identityId },
            cancellationToken).ConfigureAwait(false);

    private static DateTimeOffset OverlapEnd(RotateSource source, DateTimeOffset now, int overlapMinutes)
    {
        // Same bound the database check enforces: greatest(least(expires_at, now + overlap), created_at).
        var proposed = now.AddMinutes(overlapMinutes);

        return proposed > source.ExpiresAt ? source.ExpiresAt
            : proposed < source.CreatedAt ? source.CreatedAt
            : proposed;
    }

    private async ValueTask<(Guid SuccessorId, AgentKeyPair Keys, Error? Failure)> InsertAndRotateAsync(
        Guid orgId,
        RotateSource source,
        Guid createdBy,
        DateTimeOffset now,
        DateTimeOffset rotationEndsAt,
        CancellationToken cancellationToken)
    {
        var successorId = Guid.CreateVersion7();
        var keys = AgentKeyPair.Generate();

        await db.ExecuteAsync(
            ServiceIdentitySql.Insert,
            new
            {
                id = successorId,
                org_id = orgId,
                pool_id = source.PoolId,
                name = source.Name,
                public_key = keys.PublicKey,
                expires_at = now.AddDays(DefaultLifetimeDays),
                created_by = createdBy,
                created_at = now,
            },
            cancellationToken).ConfigureAwait(false);

        var rotated = await db.ExecuteAsync(
            ServiceIdentitySql.RotateOld,
            new
            {
                org_id = orgId,
                id = source.Id,
                rotated_to_id = successorId,
                rotation_ends_at = rotationEndsAt,
                now,
            },
            cancellationToken).ConfigureAwait(false);
        if (rotated != 0)
        {
            return (successorId, keys, null);
        }

        // A concurrent revoke or rotation won between the read and the conditional write. Re-read so the answer
        // names the state that actually stopped it; the failed Result rolls the inserted successor back.
        var current = await ReadSourceAsync(orgId, source.Id, cancellationToken).ConfigureAwait(false);
        var conflict = current is null
            ? ServiceIdentityErrors.NotFound
            : ServiceIdentityErrors.RotationRefusal(current.RevokedAt, current.RotatedToId, current.ExpiresAt, now)
                ?? ServiceIdentityErrors.AlreadyRotated;

        return (successorId, keys, conflict);
    }

    private EnrolmentBundle BundleFor(RotateSource source, Guid successorId, AgentKeyPair keys) => new(
        Version: 1,
        successorId,
        source.PoolId,
        source.PoolKey,
        keys.PrivateKeyPem,
        keys.Fingerprint,
        login.Value.PublicBaseUrl);

    private sealed class RotateSource
    {
        public Guid Id { get; set; }

        public Guid PoolId { get; set; }

        public string PoolKey { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public DateTimeOffset ExpiresAt { get; set; }

        public DateTimeOffset? RevokedAt { get; set; }

        public Guid? RotatedToId { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }
}
