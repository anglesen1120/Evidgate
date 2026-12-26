using System.Text.Json;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;

namespace Evidgate.Modules.Healing.Application;

/// <summary>One AI consent as the opt-in routes answer it; <c>state</c> shows a stale request as expired.</summary>
/// <param name="Id">The consent's id.</param>
/// <param name="Provider">The destination the tenant consented to.</param>
/// <param name="State">The stored state, with a requested row past its window shown as expired.</param>
/// <param name="Scope">The stored scope document.</param>
/// <param name="RequestedBy">The member who asked.</param>
/// <param name="RequestedAt">When the request was made.</param>
/// <param name="RequestedExpiresAt">When the request can no longer be approved.</param>
/// <param name="ApprovedBy">The second member who approved it, or null.</param>
/// <param name="ApprovedAt">When it was approved, or null.</param>
/// <param name="TestDataOnlyAcknowledged">Whether the approver acknowledged the test-data-only term.</param>
/// <param name="ClosedBy">The member who rejected it, or null.</param>
/// <param name="ClosedAt">When it was rejected or expired, or null.</param>
/// <param name="CloseReason">Why it was rejected or closed, or null.</param>
/// <param name="RevokedBy">The member who revoked it, or null.</param>
/// <param name="RevokedAt">When it was revoked, or null.</param>
/// <param name="RevokeReason">Why it was revoked, or null.</param>
/// <param name="Mode">How the consent was given: <c>two_person</c> or <c>sole_member</c>.</param>
internal sealed record HealingOptInView(
    Guid Id,
    string Provider,
    string State,
    JsonElement Scope,
    Guid RequestedBy,
    DateTimeOffset RequestedAt,
    DateTimeOffset RequestedExpiresAt,
    Guid? ApprovedBy,
    DateTimeOffset? ApprovedAt,
    bool TestDataOnlyAcknowledged,
    Guid? ClosedBy,
    DateTimeOffset? ClosedAt,
    string? CloseReason,
    Guid? RevokedBy,
    DateTimeOffset? RevokedAt,
    string? RevokeReason,
    string Mode)
{
    /// <summary>The wire shape of a stored row, with a stale request shown as expired without a write.</summary>
    /// <param name="row">The stored row.</param>
    /// <param name="now">The current instant.</param>
    internal static HealingOptInView Of(HealingOptInRow row, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(row);

        var state = row.State == HealingOptInStates.Requested && row.RequestedExpiresAt <= now
            ? HealingOptInStates.Expired
            : row.State;

        using var scope = JsonDocument.Parse(row.Scope);
        return new HealingOptInView(
            row.Id,
            row.Provider,
            state,
            scope.RootElement.Clone(),
            row.RequestedBy,
            row.RequestedAt,
            row.RequestedExpiresAt,
            row.ApprovedBy,
            row.ApprovedAt,
            row.TestDataOnlyAcknowledged,
            row.ClosedBy,
            row.ClosedAt,
            row.CloseReason,
            row.RevokedBy,
            row.RevokedAt,
            row.RevokeReason,
            row.Mode);
    }
}

/// <summary>One cursor page of an org's AI consents, newest request first.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">Opaque position of the next page, or null on the last one.</param>
/// <param name="SoleConsentAvailable">Whether the caller is the only active member, so may consent alone.</param>
/// <param name="Provider">
/// Where this deployment sends data: the only name a new request may carry, or null when no provider is configured.
/// </param>
internal sealed record HealingOptInPage(
    IReadOnlyList<HealingOptInView> Items,
    string? NextCursor,
    bool SoleConsentAvailable,
    string? Provider);

/// <summary>The shared checks of the opt-in routes: member caller, org match, body hash and audit-safe reason.</summary>
internal static class HealingOptInGuard
{
    /// <summary>Longest reason a close stores and an audit metadata value accepts.</summary>
    internal const int MaxReasonLength = 256;

    /// <summary>
    /// What every consent command checks first: a signed-in member, the caller's own org and a body matching its
    /// closed schema. The document is the caller's to dispose.
    /// </summary>
    internal static (Guid Actor, JsonDocument? Body, Error? Refusal) Open(
        IRequestPrincipalAccessor principals,
        ITenantScopeAccessor scopes,
        Guid orgId,
        ReadOnlyMemory<byte> body,
        ContractSchemaSet schemas,
        string schemaKey)
    {
        var (actor, memberRefusal) = Member(principals);
        if (memberRefusal is not null)
        {
            return (default, null, memberRefusal);
        }

        if (OrgMismatch(orgId, scopes) is { } mismatch)
        {
            return (default, null, mismatch);
        }

        var (document, bodyError) = ParseBody(body, schemas, schemaKey);
        return (actor, document, bodyError);
    }

    /// <summary>Names the consent a command changed on its audit entry.</summary>
    internal static void Describe(IAuditTrail audit, HealingOptInRow row, string? reason = null)
    {
        var metadata = HealingOptInAudit.Metadata(row.Provider);
        metadata["status"] = row.State;

        // Only an approval has a mode: a request nobody approved yet carries the column's default.
        if (row.ApprovedBy is not null)
        {
            metadata["mode"] = row.Mode;
        }
        if (reason is not null)
        {
            metadata["reason"] = reason;
        }

        audit.Describe(new AuditObject("healing_optin", row.Id.ToString("D"), Metadata: metadata));
    }

    /// <summary>The signed-in member actor, or a 403 refusal for agent, CI and service identities.</summary>
    /// <param name="principals">The resolved principal.</param>
    internal static (Guid Actor, Error? Refusal) Member(IRequestPrincipalAccessor principals) =>
        principals.Current is { Kind: PrincipalKind.Member, UserId: { } userId }
            ? (userId, null)
            : (default, HealingOptInErrors.MembersOnly);

    /// <summary>404 when the path's <c>{o}</c> is not the tenant the request runs as.</summary>
    /// <param name="orgId">The org from the route.</param>
    /// <param name="scopes">The request's tenant scope.</param>
    internal static Error? OrgMismatch(Guid orgId, ITenantScopeAccessor scopes) =>
        scopes.Require().OrgId == orgId ? null : HealingOptInErrors.OrgNotVisible;

    /// <summary>The RFC 8785 digest of the body, falling back to the raw digest when it cannot be canonicalized.</summary>
    /// <param name="body">The request body.</param>
    internal static string BodyHash(ReadOnlyMemory<byte> body)
    {
        try
        {
            return CanonicalHash.Compute(body.Span);
        }
        catch (JsonCanonicalizationException)
        {
            return RawSha256(body);
        }
        catch (JsonException)
        {
            return RawSha256(body);
        }
    }

    /// <summary>Validates a body against the route's closed schema and returns its document, or the 422 envelope.</summary>
    /// <param name="body">The request body.</param>
    /// <param name="schemas">The compiled contracts.</param>
    /// <param name="schemaKey">The closed request schema.</param>
    private static (JsonDocument? Document, Error? Error) ParseBody(
        ReadOnlyMemory<byte> body,
        ContractSchemaSet schemas,
        string schemaKey)
    {
        var mismatch = $"the request body does not match {schemaKey}";
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return (null, Error.Invalid(mismatch));
        }

        // Screened before validation, which reads every string and cannot read an unpaired surrogate.
        if (UnstorableJsonText.HasUnstorableText(document.RootElement))
        {
            document.Dispose();
            return (null, Error.Invalid("the request body carries text that cannot be stored"));
        }

        var validation = schemas.Validate(schemaKey, body);
        if (!validation.IsValid)
        {
            document.Dispose();
            return (null, Error.Invalid(
                mismatch,
                [.. validation.Errors.Select(error => new ErrorDetail(error.Path, error.Reason, error.Index))]));
        }

        return (document, null);
    }

    /// <summary>The reason of a close body, or a 422 <c>optin_invalid</c> when missing, out of range or unstorable.</summary>
    /// <param name="document">The validated close body.</param>
    /// <param name="refusal">The refusal, or null when accepted.</param>
    internal static string? Reason(JsonDocument document, out Error? refusal)
    {
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("reason", out var property)
            || property.ValueKind != JsonValueKind.String)
        {
            refusal = HealingOptInErrors.Invalid("reason", "required", "the close needs a reason");
            return null;
        }

        var reason = property.GetString()!;
        if (reason.Length == 0 || CountRunes(reason) > MaxReasonLength)
        {
            refusal = HealingOptInErrors.Invalid(
                "reason",
                "out_of_range",
                $"the reason must be 1..{MaxReasonLength} characters");
            return null;
        }

        if (AuditMetadata.ValueOutcome(reason) != AuditMetadata.MetadataValueOutcome.Accepted)
        {
            refusal = HealingOptInErrors.Invalid(
                "reason",
                "invalid_value",
                "the reason cannot be stored in the audit trail");
            return null;
        }

        refusal = null;
        return reason;
    }

    private static string RawSha256(ReadOnlyMemory<byte> body) =>
        "raw-sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body.Span));

    private static int CountRunes(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }
}
