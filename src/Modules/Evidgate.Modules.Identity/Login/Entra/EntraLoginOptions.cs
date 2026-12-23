using System.ComponentModel.DataAnnotations;
using Evidgate.Modules.Identity.Login.Oidc;

namespace Evidgate.Modules.Identity.Login.Entra;

/// <summary>
/// Configuration of Microsoft Entra ID sign-in bound from <c>EVIDGATE:OIDC:ENTRA</c>. Entra is optional per
/// deployment: with neither <see cref="ClientId"/> nor the client secret set, and no client published by
/// staff, it does not exist (its routes answer 404 <c>not_found</c> and it is not listed); with exactly one of
/// the two deployment values set the host refuses to start.
/// </summary>
/// <remarks>
/// <see cref="ClientSecret"/> has an internal setter, so the configuration binder skips it; it is resolved
/// through <c>ISecretProvider</c> by <see cref="EntraLoginOptionsSecretPostConfigure"/>. The endpoints sit on
/// the multi-tenant <c>organizations</c> authority: any work or school tenant may sign in, and the tenant
/// that did is carried in the token's <c>tid</c> claim, which the organization's allow list is matched against.
/// </remarks>
internal sealed class EntraLoginOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "EVIDGATE:OIDC:ENTRA";

    /// <summary>Application (client) id of the platform's Entra app registration; plain configuration.</summary>
    public string? ClientId { get; init; }

    /// <summary>Client secret, resolved through <c>ISecretProvider</c> and never bound, logged or put in a message.</summary>
    public string? ClientSecret { get; internal set; }

    /// <summary>Authorization endpoint the browser is sent to (never called by the server).</summary>
    public string AuthorizationEndpoint { get; init; } = EntraEndpoints.AuthorizationEndpoint;

    /// <summary>Token endpoint of the authorization-code exchange; must stay on the outbound allow-list.</summary>
    public string TokenEndpoint { get; init; } = EntraEndpoints.TokenEndpoint;

    /// <summary>JWKS document that publishes the ID-token signing keys; must stay on the outbound allow-list.</summary>
    public string JwksUri { get; init; } = EntraEndpoints.JwksUri;

    /// <summary>Tolerance applied to <c>exp</c> and <c>nbf</c>, in seconds (0..300).</summary>
    [Range(0, 300)]
    public int ClockSkewSeconds { get; init; } = 60;

    /// <summary>How long a fetched JWKS document is trusted without a refresh attempt, in seconds.</summary>
    [Range(30, 86400)]
    public int JwksTtlSeconds { get; init; } = 3600;

    /// <summary>The soonest an unknown <c>kid</c> may force another JWKS fetch, in seconds.</summary>
    [Range(1, 3600)]
    public int JwksMinRefreshSeconds { get; init; } = 30;

    /// <summary>Hard timeout of one outbound provider call, in seconds.</summary>
    [Range(1, 30)]
    public int HttpTimeoutSeconds { get; init; } = 5;

    /// <summary>Largest provider response body the server reads, in bytes; a longer body is refused unread.</summary>
    [Range(1024, 1048576)]
    public int MaxResponseBytes { get; init; } = 65536;
}

/// <summary>The fixed endpoints and tenant rules of Microsoft Entra ID sign-in. The allow-list is a code constant, never configuration.</summary>
internal static class EntraEndpoints
{
    /// <summary>Authority host of the sign-in and token endpoints and of every issuer.</summary>
    internal const string Host = "login.microsoftonline.com";

    /// <summary>Second Microsoft authority host the outbound allow-list admits (the legacy spelling of the same service).</summary>
    internal const string LegacyHost = "login.microsoft.com";

    /// <summary>Default authorization endpoint of the multi-tenant authority.</summary>
    internal const string AuthorizationEndpoint = "https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize";

    /// <summary>Default token endpoint of the multi-tenant authority.</summary>
    internal const string TokenEndpoint = "https://login.microsoftonline.com/organizations/oauth2/v2.0/token";

    /// <summary>Default key document of the multi-tenant authority (tenant-independent metadata, per-key issuer).</summary>
    internal const string JwksUri = "https://login.microsoftonline.com/organizations/discovery/v2.0/keys";

    /// <summary>The issuer template of a v2.0 ID token; the token's own <c>tid</c> replaces the placeholder.</summary>
    internal const string TenantPlaceholder = "{tenantid}";

    /// <summary>
    /// The tenant Microsoft uses for personal accounts. A consumer identity has no organization behind it, so
    /// it never signs in through the work-and-school authority.
    /// </summary>
    internal static readonly Guid PersonalAccountsTenantId = new("9188040d-6c67-4c5b-b112-36a304b66dad");

    /// <summary>The only hosts the server itself may call over https.</summary>
    internal static readonly string[] OutboundHosts = [Host, LegacyHost];

    /// <summary>The issuer of an ID token minted in <paramref name="tenantId"/>.</summary>
    /// <param name="tenantId">The token's <c>tid</c>.</param>
    internal static string IssuerOf(Guid tenantId) => $"https://{Host}/{tenantId:D}/v2.0";

    /// <summary>True when <paramref name="uri"/> is https, carries no userinfo, keeps the default port and targets an allow-listed host.</summary>
    /// <param name="uri">The endpoint to check.</param>
    internal static bool IsAllowlistedOutbound(Uri uri) => OidcOutboundAllowlist.IsAllowed(uri, OutboundHosts);
}

/// <summary>The allow-list in front of Entra's primary handler (see <see cref="OidcOutboundAllowlistHandler"/>).</summary>
internal sealed class EntraOutboundAllowlistHandler() : OidcOutboundAllowlistHandler(EntraEndpoints.OutboundHosts);
