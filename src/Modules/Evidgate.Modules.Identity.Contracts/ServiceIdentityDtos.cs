using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;

namespace Evidgate.Modules.Identity.Contracts;

/// <summary>Body of <c>POST /v1/orgs/{o}/service-identities</c>.</summary>
/// <param name="Name">Label shown in the list.</param>
/// <param name="PoolId">The one agent pool the identity belongs to, for its whole life.</param>
/// <param name="ExpiresAt">Hard expiry, at most 365 days ahead; 90 days when absent.</param>
public sealed record CreateServiceIdentityRequest(string Name, Guid? PoolId, DateTimeOffset? ExpiresAt);

/// <summary>Response of the create route: the metadata plus the enrolment bundle, shown exactly once.</summary>
/// <param name="Id">Identity id.</param>
/// <param name="Name">Label chosen by the creator.</param>
/// <param name="PoolId">The pool the identity belongs to.</param>
/// <param name="ExpiresAt">When the identity stops authenticating.</param>
/// <param name="Bundle">What the agent needs to sign in; it holds the private key and cannot be read again.</param>
public sealed record ServiceIdentityCreatedResponse(
    Guid Id,
    string Name,
    Guid PoolId,
    DateTimeOffset ExpiresAt,
    EnrolmentBundle Bundle);

/// <summary>Body of <c>POST /v1/service-identities/{s}/rotate</c>.</summary>
/// <param name="OverlapMinutes">How long the old key keeps working: 0 to 4320, 1440 when absent.</param>
// Unknown members are refused: a misspelt `overlap_minutes` must not quietly keep the old key for a day.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RotateServiceIdentityRequest(int? OverlapMinutes = null);

/// <summary>
/// Response of the rotate route: the new identity, plus the enrolment bundle in the first answer only.
/// </summary>
/// <param name="Id">The new identity's id.</param>
/// <param name="Name">The name it shares with the old identity.</param>
/// <param name="PoolId">The pool it shares with the old identity.</param>
/// <param name="ExpiresAt">When the new identity stops authenticating.</param>
/// <param name="RotatedFromId">The identity whose key it replaces.</param>
/// <param name="RotationEndsAt">When the old identity stops authenticating.</param>
/// <param name="Bundle">What the agent needs to sign in; absent on a reused <c>Idempotency-Key</c>.</param>
public sealed record RotatedServiceIdentityResponse(
    Guid Id,
    string Name,
    Guid PoolId,
    DateTimeOffset ExpiresAt,
    Guid RotatedFromId,
    DateTimeOffset RotationEndsAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EnrolmentBundle? Bundle = null);

/// <summary>The enrolment bundle of <c>contracts/agent/enrolment-bundle.v1.json</c>.</summary>
/// <param name="Version">Bundle format, currently 1.</param>
/// <param name="IdentityId">The <c>iss</c> and <c>sub</c> of every assertion.</param>
/// <param name="PoolId">The pool the identity belongs to.</param>
/// <param name="PoolKey">The pool's key, for the operator who installs the bundle.</param>
/// <param name="PrivateKey">PKCS#8 PEM of an ECDSA P-256 key. The server keeps no copy.</param>
/// <param name="PublicKeyFingerprint"><c>sha256:</c> over the DER SubjectPublicKeyInfo of the public key.</param>
/// <param name="ApiBaseUrl">The server's public address; absent when the deployment configures none.</param>
public sealed record EnrolmentBundle(
    int Version,
    Guid IdentityId,
    Guid PoolId,
    string PoolKey,
    string PrivateKey,
    string PublicKeyFingerprint,
    string? ApiBaseUrl)
{
    /// <summary>
    /// The record's textual form without the key, so a log line, an exception message or a debugger that prints the
    /// bundle, or the response that holds it, never prints the private key.
    /// </summary>
    /// <param name="builder">The builder the record's text is written into.</param>
    /// <returns><see langword="true"/>, because this method always writes members.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Version = ").Append(Version.ToString(CultureInfo.InvariantCulture));
        builder.Append(", IdentityId = ").Append(IdentityId);
        builder.Append(", PoolId = ").Append(PoolId);
        builder.Append(", PublicKeyFingerprint = ").Append(PublicKeyFingerprint);
        return true;
    }
}

/// <summary>A service identity as listed: metadata only, no key material.</summary>
/// <param name="Id">Identity id.</param>
/// <param name="Name">Label chosen by the creator.</param>
/// <param name="PoolId">The pool the identity belongs to.</param>
/// <param name="Status"><c>active</c>, <c>rotated</c>, <c>expired</c> or <c>revoked</c>.</param>
/// <param name="ExpiresAt">When the identity stops authenticating.</param>
/// <param name="RotatedToId">The identity that replaced it, or null.</param>
/// <param name="RotationEndsAt">When a rotated identity stops authenticating, or null.</param>
/// <param name="RevokedAt">When it was revoked, or null.</param>
/// <param name="LastSeenAt">Last token exchange, written at most once a minute, or null.</param>
/// <param name="CreatedBy">The member who created it.</param>
/// <param name="CreatedAt">When it was created.</param>
public sealed record ServiceIdentityView(
    Guid Id,
    string Name,
    Guid PoolId,
    string Status,
    DateTimeOffset ExpiresAt,
    Guid? RotatedToId,
    DateTimeOffset? RotationEndsAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset? LastSeenAt,
    Guid CreatedBy,
    DateTimeOffset CreatedAt);

/// <summary>Cursor page of service identities.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">Opaque cursor or null.</param>
public sealed record ServiceIdentityListResponse(IReadOnlyList<ServiceIdentityView> Items, string? NextCursor);

/// <summary>Body of <c>POST /v1/agents/token</c>.</summary>
/// <param name="Assertion">An ES256 JWT signed with the identity's private key.</param>
public sealed record AgentTokenRequest(string? Assertion)
{
    /// <summary>The record's textual form without the assertion, which authenticates until it expires.</summary>
    /// <param name="builder">The builder the record's text is written into.</param>
    /// <returns><see langword="true"/>, because this method always writes members.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Assertion = ")
            .Append(Assertion is null ? "none" : Assertion.Length.ToString(CultureInfo.InvariantCulture) + " chars");
        return true;
    }
}

/// <summary>A short agent token.</summary>
/// <param name="Token">The bearer token; its only rights are <c>job:claim</c> and <c>job:execute</c>.</param>
/// <param name="ExpiresAt">When the token stops authenticating.</param>
/// <param name="PoolId">The pool the token is bound to.</param>
public sealed record AgentTokenResponse(string Token, DateTimeOffset ExpiresAt, Guid PoolId)
{
    /// <summary>The record's textual form without the token.</summary>
    /// <param name="builder">The builder the record's text is written into.</param>
    /// <returns><see langword="true"/>, because this method always writes members.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Token = ").Append(Token.Length.ToString(CultureInfo.InvariantCulture)).Append(" chars");
        builder.Append(", ExpiresAt = ").Append(ExpiresAt);
        builder.Append(", PoolId = ").Append(PoolId);
        return true;
    }
}
