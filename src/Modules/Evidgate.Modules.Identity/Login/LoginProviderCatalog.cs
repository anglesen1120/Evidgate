namespace Evidgate.Modules.Identity.Login;

/// <summary>
/// The one lookup of a provider by route value, shared by the login and link routes so an unoffered provider
/// (an Entra deployment without credentials) is invisible to both in the same way: it is simply not found.
/// </summary>
internal static class LoginProviderCatalog
{
    /// <summary>The offered provider registered under exactly <paramref name="provider"/> (lower case, ordinal), or null.</summary>
    /// <param name="providers">The registered providers.</param>
    /// <param name="provider">The route value.</param>
    internal static ILoginProvider? Find(IEnumerable<ILoginProvider> providers, string? provider)
    {
        if (providers is null || string.IsNullOrEmpty(provider))
        {
            return null;
        }

        foreach (var candidate in providers)
        {
            if (candidate.IsOffered && string.Equals(candidate.Name, provider, StringComparison.Ordinal))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The names of the offered providers that are configured, in registration order: what a visitor may be shown.</summary>
    /// <param name="providers">The registered providers.</param>
    internal static string[] ConfiguredNames(IEnumerable<ILoginProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        return [.. providers.Where(candidate => candidate.IsOffered && candidate.IsConfigured).Select(candidate => candidate.Name)];
    }
}
