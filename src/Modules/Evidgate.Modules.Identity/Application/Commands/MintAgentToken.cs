using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Identity.Application.Commands;

/// <summary>
/// The second half of <c>POST /v1/agents/token</c>, run in the tenant the identity id resolved to: verify the
/// assertion with the stored key, then the identity's status, then spend the assertion id and mint.
/// </summary>
/// <param name="IdentityId">The identity the assertion claims to be from.</param>
/// <param name="Assertion">The signed assertion.</param>
internal sealed record MintAgentTokenCommand(Guid IdentityId, string Assertion) : ICommand<Result<AgentTokenResponse>>
{
    /// <summary>The generated record form would print the assertion.</summary>
    public override string ToString() => nameof(MintAgentTokenCommand);
}

/// <summary>Handler of <see cref="MintAgentTokenCommand"/>. A refusal rolls the transaction back.</summary>
[CredentialAuthenticated]
[AuditedAction("service_identity.token_mint")]
internal sealed class MintAgentTokenCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    AgentTokens tokens,
    TimeProvider clock,
    IAuditTrail audit)
    : ICommandHandler<MintAgentTokenCommand, Result<AgentTokenResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<AgentTokenResponse>> Handle(
        MintAgentTokenCommand command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Identity, nameof(MintAgentTokenCommand));

        var orgId = scopes.Require().OrgId;
        var now = clock.GetUtcNow();
        var row = await db.QuerySingleOrDefaultAsync<ServiceIdentityRow>(
            ServiceIdentitySql.Read,
            new { org_id = orgId, id = command.IdentityId },
            cancellationToken).ConfigureAwait(false);

        // The key is proven first: without it nobody learns whether the identity is revoked or expired.
        var assertion = row is null
            ? null
            : await AgentAssertion.VerifyAsync(command.Assertion, command.IdentityId, row.PublicKey, now)
                .ConfigureAwait(false);
        if (row is null || assertion is null || !row.OrgActive)
        {
            return Result.Failure<AgentTokenResponse>(AgentErrors.Refused);
        }

        switch (ServiceIdentityStatus.AuthState(row.RevokedAt, row.RotationEndsAt, row.ExpiresAt, now))
        {
            case ServiceIdentityStatus.Revoked:
                return Result.Failure<AgentTokenResponse>(AgentErrors.Revoked);
            case ServiceIdentityStatus.Expired:
                return Result.Failure<AgentTokenResponse>(AgentErrors.Expired);
        }

        return await SpendAndMintAsync(command.IdentityId, row.PoolId, assertion, now, cancellationToken)
            .ConfigureAwait(false);
    }

    // The insert is the one-use proof: only the caller that wrote the assertion id gets a token.
    private async ValueTask<Result<AgentTokenResponse>> SpendAndMintAsync(
        Guid identityId,
        Guid poolId,
        VerifiedAssertion assertion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var spent = await db.ExecuteAsync(
            ServiceIdentitySql.InsertIssue,
            new { org_id = orgId, id = identityId, assertion_id = assertion.Id, expires_at = assertion.ExpiresAt },
            cancellationToken).ConfigureAwait(false);
        if (spent == 0)
        {
            return Result.Failure<AgentTokenResponse>(AgentErrors.Refused);
        }

        var minted = tokens.Mint(orgId, poolId, identityId);

        await db.ExecuteAsync(
            ServiceIdentitySql.Touch,
            new { org_id = orgId, id = identityId, now },
            cancellationToken).ConfigureAwait(false);

        audit.Describe(new AuditObject("service_identity", identityId.ToString("D")));

        return Result.Success(new AgentTokenResponse(minted.Token, minted.ExpiresAt, poolId));
    }
}
