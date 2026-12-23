using Evidgate.BuildingBlocks.Persistence.PlatformSettings;

namespace Evidgate.Modules.Identity.Login.Settings;

/// <summary>
/// Which client a customer sign-in uses: the pair staff published for the provider, or the deployment's own
/// configuration until a secret has been published. Staff sign-in does not come through here.
/// </summary>
internal sealed class LoginClients(IPlatformSettings settings)
{
    /// <summary>The client a new attempt would use, read at this call.</summary>
    internal ValueTask<LoginClientState> CurrentAsync(ILoginProvider provider, CancellationToken cancellationToken) =>
        StateAsync(provider, fresh: true, cancellationToken);

    /// <summary>The same, from the revision this process last applied: what the sign-in page lists.</summary>
    internal ValueTask<LoginClientState> ListedAsync(ILoginProvider provider, CancellationToken cancellationToken) =>
        StateAsync(provider, fresh: false, cancellationToken);

    /// <summary>
    /// The client an attempt started with, or null when it can no longer be used: its secret version is retired or
    /// unreadable, or the deployment's configured client id is no longer the one it started with.
    /// </summary>
    internal async ValueTask<LoginClient?> OpenAsync(
        ILoginProvider provider, LoginClientPin pin, CancellationToken cancellationToken)
    {
        if (!provider.HasEndpoints)
        {
            return null;
        }

        if (pin.SecretVersion is not { } version)
        {
            return provider.DeploymentClient is { } configured
                && string.Equals(configured.ClientId, pin.ClientId, StringComparison.Ordinal)
                    ? configured
                    : null;
        }

        if (provider.SettingsGroup is not { } group)
        {
            return null;
        }

        var secret = await settings
            .ReadSecretVersionAsync(group, SignInSettings.ClientSecret, version, cancellationToken)
            .ConfigureAwait(false);

        return secret is null ? null : new LoginClient(pin.ClientId, secret, version);
    }

    private async ValueTask<LoginClientState> StateAsync(
        ILoginProvider provider, bool fresh, CancellationToken cancellationToken)
    {
        if (!provider.HasEndpoints)
        {
            return default;
        }

        if (provider.SettingsGroup is not { } group)
        {
            return LoginClientState.Of(provider.DeploymentClient);
        }

        var snapshot = fresh
            ? await settings.RequireFreshAsync(group, cancellationToken).ConfigureAwait(false)
            : await settings.CurrentAsync(group, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return new LoginClientState(null, Unreadable: true);
        }

        if (snapshot.SecretVersion(SignInSettings.ClientSecret) is not { } version)
        {
            return LoginClientState.Of(provider.DeploymentClient);
        }

        var clientId = snapshot.GetString(SignInSettings.ClientId);

        return string.IsNullOrWhiteSpace(clientId)
            ? default
            : new LoginClientState(new LoginClientPin(clientId, version));
    }
}
