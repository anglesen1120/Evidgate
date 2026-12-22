using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The audit event of a call refused because the tenant has no active consent for the destination. The gateway runs
/// outside any pipeline command, so it writes the entry itself, in the transaction that records the refused call: the
/// row and the entry commit together or not at all. The entry names the destination and nothing of the payload.
/// </summary>
internal static class HealingOptInAudit
{
    /// <summary>The action string; the audit taxonomy lists this refusal beside <c>healing_llm.blocked_leak</c>.</summary>
    internal const string Action = "healing_llm.blocked_no_optin";

    /// <summary>The object kind: the <c>healing_llm_call</c> row that records the refusal.</summary>
    internal const string ObjectType = "healing_llm_call";

    /// <summary>
    /// The destination as audit metadata. A configured host can carry a label long enough to read as a credential,
    /// which the writer refuses. The entry then omits it: a consent's row still holds the provider, and a refused
    /// call was bound for the configured one.
    /// </summary>
    internal static Dictionary<string, string> Metadata(string provider)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (AuditMetadata.ValueOutcome(provider) == AuditMetadata.MetadataValueOutcome.Accepted)
        {
            metadata["provider"] = provider;
        }

        return metadata;
    }

    /// <summary>Appends the entry to the org's chain inside the open tenant transaction of <paramref name="db"/>.</summary>
    /// <param name="audit">The audit buffer.</param>
    /// <param name="db">The tenant database of the transaction that records the call.</param>
    /// <param name="orgId">The org whose chain is extended.</param>
    /// <param name="projectId">The project the call belongs to; a tag for the project filter.</param>
    /// <param name="callId">The recorded call.</param>
    /// <param name="provider">The destination the tenant had not approved.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static async Task WriteAsync(
        IAuditTrail audit,
        ITenantDb db,
        Guid orgId,
        Guid projectId,
        Guid callId,
        string provider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(provider);

        var metadata = Metadata(provider);

        // BeginUnit joins an open unit rather than opening a second, and the flush clears the buffer: the entry is
        // appended exactly once whichever caller opened the unit.
        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject(ObjectType, callId.ToString("D"), Metadata: metadata, ProjectId: projectId));
        audit.Record(Action, new AuditActor(AuditActorTypes.System, "system"));
        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
    }
}
