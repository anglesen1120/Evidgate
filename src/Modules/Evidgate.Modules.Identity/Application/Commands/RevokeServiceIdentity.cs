using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Application.Commands;

/// <summary>
/// <c>DELETE /v1/service-identities/{s}</c>: revocation is immediate and final, and the next token exchange and the
/// next request with an unexpired token are refused. Another tenant's identity is not visible, so it answers 404;
/// revoking a revoked identity is a no-op that writes no second audit row.
/// </summary>
/// <param name="IdentityId">The identity from the route.</param>
internal sealed record RevokeServiceIdentityCommand(Guid IdentityId) : ICommand<Result>;

/// <summary>Handler of <see cref="RevokeServiceIdentityCommand"/>; row level security decides visibility.</summary>
[Permission(Permissions.ServiceIdentity.Write)]
[AuditedAction("service_identity.revoke")]
internal sealed class RevokeServiceIdentityCommandHandler(ITenantDb db, TimeProvider clock, IAuditTrail audit)
    : ICommandHandler<RevokeServiceIdentityCommand, Result>
{
    /// <inheritdoc />
    public async ValueTask<Result> Handle(RevokeServiceIdentityCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(RevokeServiceIdentityCommand));

        // One conditional write: of two concurrent revocations the second changes nothing.
        var revoked = await db.ExecuteAsync(
            ServiceIdentitySql.Revoke,
            new { id = command.IdentityId, now = clock.GetUtcNow() },
            cancellationToken).ConfigureAwait(false);

        if (revoked == 0)
        {
            if (!await db.ScalarAsync<bool>(
                    ServiceIdentitySql.Exists,
                    new { id = command.IdentityId },
                    cancellationToken).ConfigureAwait(false))
            {
                return Result.Failure(ServiceIdentityErrors.NotFound);
            }

            audit.Suppress();

            return Result.Success(StatusCodes.Status204NoContent);
        }

        audit.Describe(new AuditObject("service_identity", command.IdentityId.ToString("D")));

        return Result.Success(StatusCodes.Status204NoContent);
    }
}
