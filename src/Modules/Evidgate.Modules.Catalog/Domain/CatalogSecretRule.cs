using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Catalog.Domain;

/// <summary>
/// The secret-shape rule for the catalog's name-like fields: a fixture key, a body pointer, a seed version, a slug, a
/// requirement pointer or a URL path. It reuses the shared <see cref="SecretShape"/> patterns and exempts what a name
/// legitimately holds. A rejected value is never echoed in the refusal.
/// </summary>
internal static partial class CatalogSecretRule
{
    // Stands in for a git object id: short and not word-like, so a vendor prefix in front of it is still seen.
    private const string GitObjectIdStandIn = "0a1b2c3d";

    /// <summary>
    /// True when <paramref name="value"/> carries a credential form, or a path or dotted segment of it looks like a
    /// secret run (a vendor prefix, a long hex or random run) rather than a name. Accepted: a CI reference
    /// <c>${{ secrets.NAME }}</c>, a 40 or 64 character git object id, and the words <c>access_token</c> or
    /// <c>client_secret</c> in a name that assigns them no value.
    /// </summary>
    /// <param name="value">The name-like value as sent.</param>
    public static bool NameCarriesSecret(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (CiSecretReference().Match(value) is { Success: true } reference)
        {
            var name = reference.Groups[1].Value;

            return SecretShape.SecretNameLooksLikeValue(name) || SecretShape.NameHasSecretRun(name);
        }

        if (SecretShape.ValueHasCredentialForm(BareSecretWord().Replace(value, "name")))
        {
            return true;
        }

        foreach (var part in GitObjectId().Replace(value, GitObjectIdStandIn).Split('/', '.'))
        {
            if (SecretShape.NameHasSecretRun(part))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when <paramref name="value"/> is a URL path whose segments carry a secret-shaped run.</summary>
    /// <param name="uri">An absolute URL that already passed the scheme and userinfo checks.</param>
    public static bool UrlPathCarriesSecret(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        var path = uri.AbsolutePath;
        if (NameCarriesSecret(path))
        {
            return true;
        }

        var unescaped = Uri.UnescapeDataString(path);

        return !string.Equals(unescaped, path, StringComparison.Ordinal) && NameCarriesSecret(unescaped);
    }

    [GeneratedRegex(@"\A\s*\$\{\{\s*secrets\.([A-Za-z_][A-Za-z0-9_]*)\s*\}\}\s*\z", RegexOptions.CultureInvariant, 100)]
    private static partial Regex CiSecretReference();

    [GeneratedRegex("(?<![0-9A-Za-z])(?:[0-9A-Fa-f]{64}|[0-9A-Fa-f]{40})(?![0-9A-Za-z])", RegexOptions.CultureInvariant, 100)]
    private static partial Regex GitObjectId();

    [GeneratedRegex("(?:access_token|client_secret)(?!=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex BareSecretWord();
}
