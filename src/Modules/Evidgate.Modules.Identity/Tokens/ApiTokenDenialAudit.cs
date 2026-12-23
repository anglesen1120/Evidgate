using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>Appends <c>api_token.use_denied</c> in its own scope, unit and commit.</summary>
internal sealed class ApiTokenDenialAudit(ITenantScopeFactory scopes, ITenantDb db, IAuditTrail audit)
    : IApiTokenDenialAudit
{
    internal const string Action = "api_token.use_denied";

    /// <inheritdoc />
    public async ValueTask RecordAsync(
        Guid orgId,
        Guid projectId,
        string tokenId,
        string reason,
        CancellationToken cancellationToken)
    {
        using var unit = audit.BeginUnit();
        await using var scope = await scopes
            .BeginAsync(orgId, projectId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        audit.Describe(new AuditObject(
            "api_token",
            tokenId,
            ProjectId: projectId,
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = reason }));
        audit.Record(Action, new AuditActor(AuditActorTypes.ApiToken, tokenId));

        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
