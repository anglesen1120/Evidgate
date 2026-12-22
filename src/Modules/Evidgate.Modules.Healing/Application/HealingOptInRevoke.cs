using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// <c>POST /v1/orgs/{o}/healing/optin-requests/{id}/revoke</c>: a <c>healing:configure</c> member withdraws an
/// active consent with a reason, effective before the next send.
/// </summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="Id">The consent from the route.</param>
/// <param name="Body">The raw request body carrying <c>reason</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RevokeHealingOptInCommand(
    Guid OrgId,
    Guid Id,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string IdempotencyKey)
    : ICommand<Result<HealingOptInView>>, IIdempotentCommand
{
    /// <summary>The operation the key is claimed for: stable across a rename.</summary>
    string IIdempotentCommand.Operation => "healing:optin:revoke";

    /// <summary>The request identity the idempotency store hashes, computed from <see cref="Body"/>.</summary>
    public string BodyHash => HealingOptInGuard.BodyHash(Body);
}

/// <summary>
/// Handler of <see cref="RevokeHealingOptInCommand"/>: a storable reason is required and only an active consent
/// is revoked; the conditional update settles concurrent revocations.
/// </summary>
[AuditedAction("healing.optin.revoke")]
[Permission(Permissions.Healing.Configure)]
internal sealed class RevokeHealingOptInCommandHandler(
    HealingOptInStore store,
    Lazy<ContractSchemaSet> schemas,
    IRequestPrincipalAccessor principals,
    ITenantScopeAccessor scopes,
    IAuditTrail audit,
    TimeProvider clock)
    : ICommandHandler<RevokeHealingOptInCommand, Result<HealingOptInView>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HealingOptInView>> Handle(
        RevokeHealingOptInCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Healing, nameof(RevokeHealingOptInCommand));

        var (actor, document, refusal) = HealingOptInGuard.Open(
            principals, scopes, command.OrgId, command.Body, schemas.Value, ContractSchemaKeys.HealingOptInClose);
        if (refusal is not null)
        {
            return Result.Failure<HealingOptInView>(refusal);
        }

        using (document)
        {
            var reason = HealingOptInGuard.Reason(document!, out var reasonError);
            if (reasonError is not null)
            {
                return Result.Failure<HealingOptInView>(reasonError);
            }

            var row = await store.FindAsync(command.Id, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotFound);
            }

            if (row.State != HealingOptInStates.Active)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotActive);
            }

            var revoked = await store.RevokeAsync(command.Id, actor, reason!, cancellationToken)
                .ConfigureAwait(false);
            if (revoked is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotActive);
            }

            HealingOptInGuard.Describe(audit, revoked, reason);

            return Result.Success(HealingOptInView.Of(revoked, clock.GetUtcNow()));
        }
    }
}
