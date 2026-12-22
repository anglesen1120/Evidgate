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
/// <c>POST /v1/orgs/{o}/healing/optin-requests/{id}/reject</c>: any <c>healing:configure</c> member, the requester
/// included as a self-withdraw, closes a pending request with a reason.
/// </summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="Id">The consent from the route.</param>
/// <param name="Body">The raw request body carrying <c>reason</c>.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record RejectHealingOptInCommand(
    Guid OrgId,
    Guid Id,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string IdempotencyKey)
    : ICommand<Result<HealingOptInView>>, IIdempotentCommand
{
    /// <summary>The operation the key is claimed for: stable across a rename.</summary>
    string IIdempotentCommand.Operation => "healing:optin:reject";

    /// <summary>The request identity the idempotency store hashes, computed from <see cref="Body"/>.</summary>
    public string BodyHash => HealingOptInGuard.BodyHash(Body);
}

/// <summary>
/// Handler of <see cref="RejectHealingOptInCommand"/>: a storable reason is required, stale requests are closed
/// first, and only a pending request is rejected; the conditional update settles concurrent decisions.
/// </summary>
[AuditedAction("healing.optin.reject")]
[Permission(Permissions.Healing.Configure)]
internal sealed class RejectHealingOptInCommandHandler(
    HealingOptInStore store,
    Lazy<ContractSchemaSet> schemas,
    IRequestPrincipalAccessor principals,
    ITenantScopeAccessor scopes,
    IAuditTrail audit,
    TimeProvider clock)
    : ICommandHandler<RejectHealingOptInCommand, Result<HealingOptInView>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HealingOptInView>> Handle(
        RejectHealingOptInCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Healing, nameof(RejectHealingOptInCommand));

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

            await store.ExpireStaleAsync(cancellationToken).ConfigureAwait(false);
            var row = await store.FindAsync(command.Id, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotFound);
            }

            if (row.State != HealingOptInStates.Requested)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotRequested);
            }

            var rejected = await store.RejectAsync(command.Id, actor, reason!, cancellationToken)
                .ConfigureAwait(false);
            if (rejected is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotRequested);
            }

            HealingOptInGuard.Describe(audit, rejected, reason);

            return Result.Success(HealingOptInView.Of(rejected, clock.GetUtcNow()));
        }
    }
}
