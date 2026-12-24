using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Evidgate.Modules.Identity.Login;
using FluentValidation;
using Mediator;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Identity.Application.Commands;

/// <summary>
/// <c>POST /v1/orgs/{o}/service-identities</c>: a new agent identity of one pool. The server makes the key pair,
/// stores the public half and answers the private half once. As with an API token, a retried create makes a second
/// identity which the admin revokes: a remembered response would have to remember the private key.
/// </summary>
/// <param name="OrgId">The organization from the route.</param>
/// <param name="Name">Label shown in the list.</param>
/// <param name="PoolId">The pool the identity belongs to; a disabled pool is allowed.</param>
/// <param name="ExpiresAt">Hard expiry, at most 365 days ahead; 90 days when absent.</param>
internal sealed record CreateServiceIdentityCommand(Guid OrgId, string Name, Guid? PoolId, DateTimeOffset? ExpiresAt)
    : ICommand<Result<ServiceIdentityCreatedResponse>>;

/// <summary>Shape validation of <see cref="CreateServiceIdentityCommand"/>.</summary>
internal sealed class CreateServiceIdentityCommandValidator : AbstractValidator<CreateServiceIdentityCommand>
{
    public CreateServiceIdentityCommandValidator()
    {
        RuleFor(command => command.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name)
                && name.Trim().Length <= 120
                && !name.Any(char.IsControl)
                && !UnstorableJsonText.Unstorable(name))
            .WithErrorCode("invalid");

        RuleFor(command => command.PoolId).NotEmpty().WithErrorCode("required");
    }
}

/// <summary>Handler of <see cref="CreateServiceIdentityCommand"/>.</summary>
[Permission(Permissions.ServiceIdentity.Write)]
[AuditedAction("service_identity.create")]
internal sealed class CreateServiceIdentityCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    ICallerPermissionSet callerPermissions,
    CiSecrets secrets,
    IOptions<LoginOptions> login,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<CreateServiceIdentityCommand, Result<ServiceIdentityCreatedResponse>>
{
    private const int DefaultLifetimeDays = 90;

    private const int MaxLifetimeDays = 365;

    /// <inheritdoc />
    public async ValueTask<Result<ServiceIdentityCreatedResponse>> Handle(
        CreateServiceIdentityCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(CreateServiceIdentityCommand));

        var orgId = scopes.Require().OrgId;
        if (command.OrgId != orgId)
        {
            return Result.Failure<ServiceIdentityCreatedResponse>(ServiceIdentityErrors.PoolNotFound);
        }

        if (secrets.SigningKey is null)
        {
            return Result.Failure<ServiceIdentityCreatedResponse>(ServiceIdentityErrors.NotConfigured);
        }

        var now = clock.GetUtcNow();
        var expiresAt = command.ExpiresAt?.ToUniversalTime() ?? now.AddDays(DefaultLifetimeDays);
        if (ExpiryError(expiresAt, now) is { } expiry)
        {
            return Result.Failure<ServiceIdentityCreatedResponse>(expiry);
        }

        var creator = principals.Current is { } caller
            ? (await callerPermissions.ResolveAsync(orgId, caller, cancellationToken).ConfigureAwait(false)).MembershipId
            : null;
        if (creator is not { } createdBy)
        {
            return Result.Failure<ServiceIdentityCreatedResponse>(ServiceIdentityErrors.NoMembership);
        }

        var poolId = command.PoolId!.Value;
        var poolKey = await db.QuerySingleOrDefaultAsync<string>(
            ServiceIdentitySql.PoolKey,
            new { org_id = orgId, pool_id = poolId },
            cancellationToken).ConfigureAwait(false);
        if (poolKey is null)
        {
            return Result.Failure<ServiceIdentityCreatedResponse>(ServiceIdentityErrors.PoolNotFound);
        }

        await db.ExecuteAsync(ServiceIdentitySql.LockCreates, new { org_id = orgId }, cancellationToken)
            .ConfigureAwait(false);

        // A statement of its own: it starts after the lock is held, so it sees every create that committed meanwhile.
        var active = await db.ScalarAsync<long>(
            ServiceIdentitySql.CountActive,
            new { org_id = orgId, now },
            cancellationToken).ConfigureAwait(false);
        if (active >= ServiceIdentityErrors.MaxActivePerOrg)
        {
            return Result.Failure<ServiceIdentityCreatedResponse>(ServiceIdentityErrors.TooMany);
        }

        var identity = new NewIdentity(orgId, poolId, poolKey, command.Name.Trim(), expiresAt, createdBy, now);
        return Result.Success(await InsertAsync(identity, cancellationToken).ConfigureAwait(false));
    }

    private async ValueTask<ServiceIdentityCreatedResponse> InsertAsync(
        NewIdentity identity,
        CancellationToken cancellationToken)
    {
        var id = Guid.CreateVersion7();
        var keys = AgentKeyPair.Generate();

        await db.ExecuteAsync(
            ServiceIdentitySql.Insert,
            new
            {
                id,
                org_id = identity.OrgId,
                pool_id = identity.PoolId,
                name = identity.Name,
                public_key = keys.PublicKey,
                expires_at = identity.ExpiresAt,
                created_by = identity.CreatedBy,
                created_at = identity.CreatedAt,
            },
            cancellationToken).ConfigureAwait(false);

        audit.Describe(new AuditObject("service_identity", id.ToString("D")));

        var bundle = new EnrolmentBundle(
            Version: 1,
            id,
            identity.PoolId,
            identity.PoolKey,
            keys.PrivateKeyPem,
            keys.Fingerprint,
            login.Value.PublicBaseUrl);

        return new ServiceIdentityCreatedResponse(id, identity.Name, identity.PoolId, identity.ExpiresAt, bundle);
    }

    private static Error? ExpiryError(DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (expiresAt <= now)
        {
            return ServiceIdentityErrors.Expiry("past", "expires_at must be in the future");
        }

        return expiresAt > now.AddDays(MaxLifetimeDays)
            ? ServiceIdentityErrors.Expiry("out_of_range", "expires_at is at most 365 days ahead")
            : null;
    }

    private sealed record NewIdentity(
        Guid OrgId,
        Guid PoolId,
        string PoolKey,
        string Name,
        DateTimeOffset ExpiresAt,
        Guid CreatedBy,
        DateTimeOffset CreatedAt);
}
