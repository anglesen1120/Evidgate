using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Login.Oidc;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Login.Settings;

/// <summary>
/// The rules of a sign-in group: a new pair is stored only after the provider itself has shown that it accepts
/// it. It runs before anything is staged, with no transaction or lock open, and is never retried.
/// </summary>
/// <remarks>
/// The proof is two exchanges of one made-up authorization code. The proposed pair must be answered
/// <c>invalid_grant</c> (the client is accepted, the code is not), and the same request with a random secret must
/// be answered <c>invalid_client</c>. Without the second answer the first proves nothing, because a provider may
/// look at the code before the client. Every other answer is inconclusive and refuses the publish.
/// </remarks>
internal sealed class SignInSettingsCheck(
    IPlatformSettings settings, IHttpClientFactory clients, IOptions<LoginOptions> login)
{
    internal const string Required = "required";
    internal const string Invalid = "invalid";
    internal const string Rejected = "client_rejected";
    internal const string NotVerified = "not_verified";
    internal const string TimedOut = "validation_timeout";

    private const string SecretPath = "/secrets/" + SignInSettings.ClientSecret;
    private const string InvalidClient = "invalid_client";

    internal async ValueTask<Error?> CheckAsync(
        string group,
        SignInEndpoint endpoint,
        PlatformSettingsCandidate candidate,
        CancellationToken cancellationToken)
    {
        var clientId = candidate.Proposed.GetProperty(SignInSettings.ClientId).GetString();
        if (string.IsNullOrEmpty(clientId) || clientId.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return Refused("/fields/" + SignInSettings.ClientId, Invalid);
        }

        var secret = candidate.NewSecret(SignInSettings.ClientSecret);
        if (secret is null)
        {
            var snapshot = await settings.RequireFreshAsync(group, cancellationToken).ConfigureAwait(false);
            if (snapshot is not null && snapshot.SecretVersion(SignInSettings.ClientSecret) is null)
            {
                return Refused(SecretPath, Required);
            }

            // The stored secret stays with the same client id: nothing about the pair changes.
            if (string.Equals(
                    clientId, candidate.Current.GetProperty(SignInSettings.ClientId).GetString(), StringComparison.Ordinal))
            {
                return null;
            }

            secret = snapshot is null
                ? null
                : await settings.ReadSecretAsync(snapshot, SignInSettings.ClientSecret, cancellationToken)
                    .ConfigureAwait(false);
            if (secret is null)
            {
                return Refused(SecretPath, NotVerified);
            }
        }

        return await RefusalAsync(endpoint, clientId, secret, cancellationToken).ConfigureAwait(false) is { } reason
            ? Refused(SecretPath, reason)
            : null;
    }

    /// <summary>Null when the provider accepted the pair; otherwise why it is not verified.</summary>
    private async Task<string?> RefusalAsync(
        SignInEndpoint endpoint, string clientId, string secret, CancellationToken cancellationToken)
    {
        if (login.Value.CallbackUri(endpoint.Provider) is not { } redirectUri)
        {
            return NotVerified;
        }

        var pair = new OidcExchangeSettings(
            endpoint.TokenEndpoint, clientId, secret, endpoint.HttpTimeoutSeconds, endpoint.MaxResponseBytes);
        var code = LoginAttemptSecrets.New();
        var verifier = LoginAttemptSecrets.New();
        var http = clients.CreateClient(endpoint.HttpClientName);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(endpoint.HttpTimeoutSeconds));
        try
        {
            var proposed = await OidcCodeExchange
                .RefusalCodeAsync(http, pair, code, verifier, redirectUri, deadline.Token)
                .ConfigureAwait(false);
            if (proposed is InvalidClient or "unauthorized_client")
            {
                return Rejected;
            }

            if (proposed != "invalid_grant")
            {
                return NotVerified;
            }

            var control = await OidcCodeExchange
                .RefusalCodeAsync(
                    http, pair with { ClientSecret = LoginAttemptSecrets.New() }, code, verifier, redirectUri, deadline.Token)
                .ConfigureAwait(false);

            return control == InvalidClient ? null : NotVerified;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TimedOut;
        }
        catch (Exception exception) when (OidcProviderFailure.IsUnavailable(exception, cancellationToken))
        {
            return NotVerified;
        }
    }

    private static Error Refused(string path, string reason) =>
        Error.Unprocessable(
            "settings_check_failed", "the sign-in client was not verified", [new ErrorDetail(path, reason)]);
}
