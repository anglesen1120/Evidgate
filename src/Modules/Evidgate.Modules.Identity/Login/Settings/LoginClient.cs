namespace Evidgate.Modules.Identity.Login.Settings;

/// <summary>One OAuth client a sign-in can be carried out with.</summary>
/// <param name="ClientId">The client id.</param>
/// <param name="ClientSecret">The client secret; never logged.</param>
/// <param name="SecretVersion">The published secret version, or null for the deployment's own configuration.</param>
internal sealed record LoginClient(string ClientId, string ClientSecret, Guid? SecretVersion)
{
    /// <summary>The deployment's pair, or null when either half is blank.</summary>
    internal static LoginClient? FromDeployment(string? clientId, string? clientSecret) =>
        string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret)
            ? null
            : new LoginClient(clientId, clientSecret, SecretVersion: null);

    /// <summary>The name of the type only: a secret never reaches a log through it.</summary>
    public override string ToString() => nameof(LoginClient);
}

/// <summary>
/// Which client an attempt started with, without its secret: what the pending-login cookie carries so the
/// callback finishes with the same pair even after a rotation.
/// </summary>
/// <param name="ClientId">The client id.</param>
/// <param name="SecretVersion">The published secret version, or null for the deployment's own configuration.</param>
internal readonly record struct LoginClientPin(string ClientId, Guid? SecretVersion);

/// <summary>The client a provider would use now.</summary>
/// <param name="Pin">The client, or null when the provider has none or the settings cannot be read.</param>
/// <param name="Unreadable">The settings could not be read, so whether there is a client is unknown.</param>
internal readonly record struct LoginClientState(LoginClientPin? Pin, bool Unreadable = false)
{
    /// <summary>No usable client is configured.</summary>
    internal bool IsOff => Pin is null && !Unreadable;

    internal static LoginClientState Of(LoginClient? client) =>
        client is null ? default : new LoginClientState(new LoginClientPin(client.ClientId, client.SecretVersion));
}
