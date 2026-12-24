using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Outbox;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>
/// The outbox work that turns one support-grant state change into mail for the tenant administrators. The payload
/// carries the grant id and the closed kind only: never an address, an operator or a scope.
/// </summary>
internal static class SupportGrantNotifications
{
    /// <summary>The outbox task type of a support grant mail.</summary>
    public const string TaskType = "identity.support_grant.notify";

    /// <summary><c>aggregateType</c> of the row: the grant it belongs to.</summary>
    public const string AggregateType = "support_grant";

    public const string RequestedKind = "requested";

    public const string ApprovedKind = "approved";

    public const string ExpiredKind = "expired";

    /// <summary>
    /// The dedupe key of one event: <c>identity:support_grant:&lt;id&gt;:&lt;kind&gt;</c>, so a replay of one event
    /// collides while approval and expiry each get their row.
    /// </summary>
    public static string IdempotencyKey(Guid grantId, string kind) =>
        string.Create(CultureInfo.InvariantCulture, $"identity:support_grant:{grantId:D}:{kind}");

    /// <summary>The payload: ids and the closed kind only.</summary>
    public static string Payload(Guid grantId, string kind) =>
        JsonSerializer.Serialize(new { grant_id = grantId, kind });

    /// <summary>Appends one event row on the caller's tenant transaction.</summary>
    public static Task<Guid> EnqueueAsync(
        IOutboxWriter outbox,
        Guid grantId,
        string kind,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outbox);

        return outbox.EnqueueAsync(
            TaskType,
            Payload(grantId, kind),
            AggregateType,
            grantId,
            IdempotencyKey(grantId, kind),
            cancellationToken);
    }
}
