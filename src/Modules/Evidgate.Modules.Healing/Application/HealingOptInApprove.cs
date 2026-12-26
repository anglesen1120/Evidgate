using System.Text.Json;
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
using Evidgate.Modules.Identity.Contracts;
using Mediator;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// <c>POST /v1/orgs/{o}/healing/optin-requests/{id}/approve</c>: a second member acknowledges the test-data-only
/// term and turns a live request active. The requester approves their own request only as the workspace's one
/// active member, and says so with <c>sole_member_acknowledged</c>.
/// </summary>
/// <param name="OrgId">The org from the route.</param>
/// <param name="Id">The consent from the route.</param>
/// <param name="Body">The raw request body carrying the acknowledgements.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record ApproveHealingOptInCommand(
    Guid OrgId,
    Guid Id,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string IdempotencyKey)
    : ICommand<Result<HealingOptInView>>, IIdempotentCommand
{
    /// <summary>The operation the key is claimed for: stable across a rename.</summary>
    string IIdempotentCommand.Operation => "healing:optin:approve";

    /// <summary>The request identity the idempotency store hashes, computed from <see cref="Body"/>.</summary>
    public string BodyHash => HealingOptInGuard.BodyHash(Body);
}

/// <summary>
/// Handler of <see cref="ApproveHealingOptInCommand"/>: the body must acknowledge the test-data-only term, the consent
/// must be an unexpired request of another member (or the caller's own, when the caller is the only active member),
/// and the conditional update keeps two concurrent approvals from both succeeding.
/// </summary>
[AuditedAction("healing.optin.approve")]
[Permission(Permissions.Healing.Configure)]
internal sealed class ApproveHealingOptInCommandHandler(
    HealingOptInStore store,
    Lazy<ContractSchemaSet> schemas,
    IRequestPrincipalAccessor principals,
    ITenantScopeAccessor scopes,
    IMembership memberships,
    IAuditTrail audit,
    TimeProvider clock)
    : ICommandHandler<ApproveHealingOptInCommand, Result<HealingOptInView>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HealingOptInView>> Handle(
        ApproveHealingOptInCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(
            ModuleName.Healing, nameof(ApproveHealingOptInCommand));

        var (actor, document, refusal) = HealingOptInGuard.Open(
            principals, scopes, command.OrgId, command.Body, schemas.Value, ContractSchemaKeys.HealingOptInApprove);
        if (refusal is not null)
        {
            return Result.Failure<HealingOptInView>(refusal);
        }

        using (document)
        {
            if (Acknowledged(document!.RootElement) is { } ackError)
            {
                return Result.Failure<HealingOptInView>(ackError);
            }

            var row = await store.FindAsync(command.Id, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotFound);
            }

            if (row.State != HealingOptInStates.Requested
                || row.RequestedExpiresAt <= clock.GetUtcNow())
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotRequested);
            }

            var soleAcknowledged = IsTrue(document.RootElement, "sole_member_acknowledged");
            var (mode, personRefusal) = await ModeAsync(
                command.OrgId, row, actor, soleAcknowledged, cancellationToken).ConfigureAwait(false);
            if (personRefusal is not null)
            {
                return Result.Failure<HealingOptInView>(personRefusal);
            }

            var approved = await store.ApproveAsync(command.Id, actor, mode, cancellationToken).ConfigureAwait(false);
            if (approved is null)
            {
                return Result.Failure<HealingOptInView>(HealingOptInErrors.NotRequested);
            }

            HealingOptInGuard.Describe(audit, approved);

            return Result.Success(HealingOptInView.Of(approved, clock.GetUtcNow()));
        }
    }

    // Who may approve: another member (two_person), or the requester while no other member is active (sole_member).
    private async Task<(string Mode, Error? Refusal)> ModeAsync(
        Guid orgId,
        HealingOptInRow row,
        Guid actor,
        bool soleAcknowledged,
        CancellationToken cancellationToken)
    {
        if (row.RequestedBy != actor)
        {
            return (HealingOptInModes.TwoPerson, soleAcknowledged ? HealingOptInErrors.SoleFlagNotApplicable : null);
        }

        // Joins are held: one already under way commits first and is counted, a later one waits for this approval.
        var alone = soleAcknowledged
            && await memberships.IsSoleActiveMemberAsync(orgId, actor, holdJoins: true, cancellationToken)
                .ConfigureAwait(false);

        return (HealingOptInModes.SoleMember, alone ? null : HealingOptInErrors.ApproverMustDiffer);
    }

    private static bool IsTrue(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty(name, out var property)
        && property.ValueKind == JsonValueKind.True;

    private static Error? Acknowledged(JsonElement root)
    {
        if (!IsTrue(root, "test_data_only_acknowledged"))
        {
            return HealingOptInErrors.Invalid(
                "test_data_only_acknowledged",
                "required",
                "approval requires acknowledging that only test data may be sent");
        }

        return null;
    }
}
