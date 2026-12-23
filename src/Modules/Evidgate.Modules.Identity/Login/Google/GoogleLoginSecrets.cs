using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Google;

/// <summary>
/// Resolves the Google client secret through <see cref="ISecretProvider"/> after the binder has run,
/// following <c>CiAuthOptionsSecretPostConfigure</c>. The property has an internal setter,
/// so <c>BindConfiguration</c> skips it and this is its only writer; validation runs after
/// post-configuration, so <see cref="GoogleLoginOptionsValidator"/> still sees the resolved value and
/// still names only the key.
/// </summary>
internal sealed class GoogleLoginOptionsSecretPostConfigure : IPostConfigureOptions<GoogleLoginOptions>
{
    private readonly ISecretProvider _secrets;

    public GoogleLoginOptionsSecretPostConfigure(ISecretProvider secrets) => _secrets = secrets;

    /// <inheritdoc />
    public void PostConfigure(string? name, GoogleLoginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.ClientSecret = _secrets.GetSecret(SecretNames.OidcGoogleClientSecret);
    }
}

/// <summary>
/// Boot validation of the Google login options: every endpoint that is present must still be an https
/// address of the fixed S4 allowlist (an override pointing anywhere else is a configuration attack, not a
/// preference), the issuer must be one of Google's two forms, and present credentials must be single
/// non-empty values.
/// </summary>
/// <remarks>
/// <para>
/// Null, empty and whitespace are one case here: ABSENT. A deployment that injects an empty value for an
/// optional key leaves the provider unconfigured (the routes answer 503) instead of failing the host at
/// boot, exactly like a key that was never set.
/// </para>
/// <para>
/// A message names the configuration key only. It never repeats a value, because the client secret and
/// the client id travel through the same object.
/// </para>
/// </remarks>
internal sealed class GoogleLoginOptionsValidator : IValidateOptions<GoogleLoginOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, GoogleLoginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        const string outboundRule = "must be https on an allowlisted Google host with no userinfo and the default port (S4)";
        OidcOptionsChecks.CheckUri(failures, Key(nameof(GoogleLoginOptions.TokenEndpoint)), options.TokenEndpoint, GoogleEndpoints.IsAllowlistedOutbound, outboundRule);
        OidcOptionsChecks.CheckUri(failures, Key(nameof(GoogleLoginOptions.JwksUri)), options.JwksUri, GoogleEndpoints.IsAllowlistedOutbound, outboundRule);
        OidcOptionsChecks.CheckUri(
            failures,
            Key(nameof(GoogleLoginOptions.AuthorizationEndpoint)),
            options.AuthorizationEndpoint,
            GoogleEndpoints.IsAllowlistedAuthorization,
            "must be an https address of accounts.google.com with no userinfo and the default port");

        if (!string.IsNullOrWhiteSpace(options.Issuer)
            && !Array.Exists(GoogleEndpoints.IssuerAliases, allowed => string.Equals(allowed, options.Issuer, StringComparison.Ordinal)))
        {
            failures.Add($"{Key(nameof(GoogleLoginOptions.Issuer))} must be {GoogleEndpoints.Issuer} (or its bare {GoogleEndpoints.IssuerAlias} alias)");
        }

        OidcOptionsChecks.CheckCredential(failures, Key(nameof(GoogleLoginOptions.ClientId)), options.ClientId, OidcOptionsChecks.MaxClientIdLength);
        OidcOptionsChecks.CheckCredential(failures, Key(nameof(GoogleLoginOptions.ClientSecret)), options.ClientSecret, OidcOptionsChecks.MaxClientSecretLength);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static string Key(string property) => $"{GoogleLoginOptions.SectionName}:{property}";
}
