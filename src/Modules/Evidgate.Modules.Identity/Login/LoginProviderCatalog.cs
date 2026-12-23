using Evidgate.Modules.Identity.Login.Settings;

namespace Evidgate.Modules.Identity.Login;

/// <summary>
/// The one lookup of a provider by route value, shared by the login and link routes so a hidden provider
/// (an Entra deployment without a client) is invisible to both in the same way: it is simply not found.
/// </summary>
internal static class LoginProviderCatalog
{
    /// <summary>
    /// The provider registered under exactly <paramref name="provider"/> (lower case, ordinal) with the client it
    /// would use now; a null provider when there is none, or it hides while it has no client.
    /// </summary>
    /// <param name="providers">The registered providers.</param>
    /// <param name="clients">Which client each provider uses now.</param>
    /// <param name="provider">The route value.</param>
    /// <param name="cancellationToken">Request abort.</param>
    internal static async ValueTask<(ILoginProvider? Provider, LoginClientState Client)> FindAsync(
        IEnumerable<ILoginProvider> providers,
        LoginClients clients,
        string? provider,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(clients);

        var named = providers.FirstOrDefault(candidate => string.Equals(candidate.Name, provider, StringComparison.Ordinal));
        if (named is null)
        {
            return default;
        }

        var client = await clients.CurrentAsync(named, cancellationToken).ConfigureAwait(false);

        return named.HiddenWithoutClient && client.IsOff ? default : (named, client);
    }

    /// <summary>The names of the providers that have a client, in registration order: what a visitor may be shown.</summary>
    /// <param name="providers">The registered providers.</param>
    /// <param name="clients">Which client each provider uses.</param>
    /// <param name="cancellationToken">Request abort.</param>
    internal static async ValueTask<string[]> ListedNamesAsync(
        IEnumerable<ILoginProvider> providers, LoginClients clients, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(clients);

        var names = new List<string>(2);
        foreach (var candidate in providers)
        {
            var client = await clients.ListedAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (client.Pin is not null)
            {
                names.Add(candidate.Name);
            }
        }

        return [.. names];
    }
}
