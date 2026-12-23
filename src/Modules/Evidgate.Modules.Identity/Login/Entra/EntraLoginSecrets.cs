using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Entra;

/// <summary>
/// Resolves the Entra client secret through <see cref="ISecretProvider"/> after the binder has run. The
/// property has an internal setter, so the binder skips it and this is its only writer; validation runs
/// after post-configuration and so sees the resolved value.
/// </summary>
internal sealed class EntraLoginOptionsSecretPostConfigure(ISecretProvider secrets) : IPostConfigureOptions<EntraLoginOptions>
{
    /// <inheritdoc />
    public void PostConfigure(string? name, EntraLoginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.ClientSecret = secrets.GetSecret(SecretNames.OidcEntraClientSecret);
    }
}

/// <summary>
/// Boot validation of the Entra login options: the client id and the client secret are both set or both
/// absent (one without the other is a half-filled deployment and fails the start, naming the missing
/// setting), every endpoint that is present stays on the allow-list, and present credentials are single
/// bounded values. A message names the setting only, never a value.
/// </summary>
internal sealed class EntraLoginOptionsValidator : IValidateOptions<EntraLoginOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, EntraLoginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        var hasId = !string.IsNullOrWhiteSpace(options.ClientId);
        var hasSecret = !string.IsNullOrWhiteSpace(options.ClientSecret);
        if (hasId && !hasSecret)
        {
            failures.Add($"{SecretNames.OidcEntraClientSecret} is missing while {IdKey} is set; set both or neither to turn Entra sign-in on or off");
        }
        else if (hasSecret && !hasId)
        {
            failures.Add($"{IdKey} is missing while {SecretNames.OidcEntraClientSecret} is set; set both or neither to turn Entra sign-in on or off");
        }

        const string outboundRule = "must be https on an allowlisted Microsoft authority host with no userinfo and the default port";
        OidcOptionsChecks.CheckUri(failures, Key(nameof(EntraLoginOptions.TokenEndpoint)), options.TokenEndpoint, EntraEndpoints.IsAllowlistedOutbound, outboundRule);
        OidcOptionsChecks.CheckUri(failures, Key(nameof(EntraLoginOptions.JwksUri)), options.JwksUri, EntraEndpoints.IsAllowlistedOutbound, outboundRule);
        OidcOptionsChecks.CheckUri(
            failures,
            Key(nameof(EntraLoginOptions.AuthorizationEndpoint)),
            options.AuthorizationEndpoint,
            EntraEndpoints.IsAllowlistedOutbound,
            outboundRule);

        OidcOptionsChecks.CheckCredential(failures, IdKey, options.ClientId, OidcOptionsChecks.MaxClientIdLength);
        OidcOptionsChecks.CheckCredential(failures, Key(nameof(EntraLoginOptions.ClientSecret)), options.ClientSecret, OidcOptionsChecks.MaxClientSecretLength);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static string IdKey => Key(nameof(EntraLoginOptions.ClientId));

    private static string Key(string property) => $"{EntraLoginOptions.SectionName}:{property}";
}
