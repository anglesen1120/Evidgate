using Evidgate.BuildingBlocks.SharedKernel.Security;

namespace Evidgate.Modules.Catalog.Domain;

/// <summary>
/// The secret-shape rule for the catalog's name-like fields: a fixture key, a body pointer, a seed version, a slug, a
/// requirement pointer or a URL path. It reuses the shared <see cref="SecretShape"/> patterns and adds the git
/// object id exemption, so a 40 or 64 hex segment (a commit or blob hash) stays accepted as a name. A rejected value
/// is never echoed in the refusal.
/// </summary>
internal static class CatalogSecretRule
{
    private const int GitObjectIdLength = 40;
    private const int GitObjectIdSha256Length = 64;

    /// <summary>
    /// True when <paramref name="value"/> carries a credential form, or a path or dotted segment of it looks like a
    /// secret run (a vendor prefix, a long hex or random run) rather than a name. A 40 or 64 character hex segment
    /// (a git object id) is exempt, because commit and seed hashes are legitimate names.
    /// </summary>
    /// <param name="value">The name-like value as sent.</param>
    public static bool NameCarriesSecret(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (SecretShape.ValueHasCredentialForm(value))
        {
            return true;
        }

        foreach (var part in value.Split('/', '.'))
        {
            if (!IsGitObjectId(part) && SecretShape.NameHasSecretRun(part))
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

    /// <summary>True when <paramref name="value"/> is 40 or 64 ASCII hex characters (a git object id).</summary>
    /// <param name="value">One path or dotted segment.</param>
    private static bool IsGitObjectId(string value)
    {
        if (value.Length is not (GitObjectIdLength or GitObjectIdSha256Length))
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!char.IsAsciiHexDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
