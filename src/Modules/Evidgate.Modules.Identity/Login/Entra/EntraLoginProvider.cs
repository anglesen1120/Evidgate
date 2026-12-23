using Evidgate.Modules.Identity.Login.Oidc;
using Evidgate.Modules.Identity.Login.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Entra;

/// <summary>
/// The Microsoft Entra ID half of federated login: an OIDC authorization-code flow with PKCE against the
/// multi-tenant <c>organizations</c> authority. It shares the code exchange and the token checks with Google
/// and adds only what is Entra's own (see <see cref="EntraIdTokenValidator"/>). Every outbound call happens
/// in <see cref="CompleteAsync"/>, which the callback runs before any database transaction is opened; the
/// class takes no database dependency. Nothing observed here is logged.
/// </summary>
internal sealed partial class EntraLoginProvider(
    HttpClient http,
    EntraIdTokenValidator validator,
    IOptions<EntraLoginOptions> options,
    ILogger<EntraLoginProvider> logger) : ILoginProvider
{
    /// <summary>Route value of this provider.</summary>
    internal const string ProviderName = "entra";

    /// <summary>Scopes the flow asks for: the subject, the profile and the address claim.</summary>
    private const string Scope = "openid profile email";

    private readonly EntraLoginOptions _options = options.Value;

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    /// <remarks>Entra exists only where an operator configured it: otherwise every route answers as for an unknown provider.</remarks>
    public bool HiddenWithoutClient => true;

    /// <inheritdoc />
    public string? SettingsGroup => SignInSettings.EntraGroup;

    /// <inheritdoc />
    public LoginClient? DeploymentClient => LoginClient.FromDeployment(_options.ClientId, _options.ClientSecret);

    /// <inheritdoc />
    public Uri BuildAuthorizationUrl(LoginAuthorizationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return OidcCodeExchange.BuildAuthorizationUrl(_options.AuthorizationEndpoint, request.ClientId, Scope, request);
    }

    /// <inheritdoc />
    public async Task<LoginProviderResult> CompleteAsync(LoginCallbackRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var exchange = await OidcCodeExchange
            .ExchangeAsync(
                http,
                new OidcExchangeSettings(
                    _options.TokenEndpoint, request.Client.ClientId, request.Client.ClientSecret, _options.HttpTimeoutSeconds, _options.MaxResponseBytes),
                request,
                cancellationToken)
            .ConfigureAwait(false);

        if (exchange.Failure is { } exchangeFailure)
        {
            LogCompletionFailed(exchange.Category);

            return LoginProviderResult.Fail(exchangeFailure);
        }

        var result = await validator
            .ValidateAsync(exchange.IdToken!, request.Nonce, request.Client.ClientId, cancellationToken)
            .ConfigureAwait(false);
        if (result.Failure is { } verificationFailure)
        {
            LogCompletionFailed(
                verificationFailure == LoginFailure.ProviderUnavailable ? OidcLogCategory.ProviderUnavailable : OidcLogCategory.TokenInvalid);
        }

        return result;
    }

    [LoggerMessage(
        EventId = 2432,
        Level = LogLevel.Warning,
        Message = "Entra login completion failed: {Category}")]
    private partial void LogCompletionFailed(string category);
}
