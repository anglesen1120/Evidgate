namespace Evidgate.Modules.Identity.Login.Oidc;

/// <summary>
/// The boot-validation checks every provider's option validator shares. A failure message names the
/// configuration key only, never a value, because the client secret and the client id travel through the
/// same object. Null, empty and whitespace are one case: ABSENT.
/// </summary>
internal static class OidcOptionsChecks
{
    /// <summary>Largest client id accepted.</summary>
    internal const int MaxClientIdLength = 256;

    /// <summary>Largest client secret accepted.</summary>
    internal const int MaxClientSecretLength = 1024;

    /// <summary>A present endpoint must still be an allow-listed https address.</summary>
    internal static void CheckUri(List<string> failures, string key, string? value, Func<Uri, bool> allowlisted, string rule)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !allowlisted(uri))
        {
            failures.Add($"{key} {rule}");
        }
    }

    /// <summary>A present credential must be a single bounded value.</summary>
    internal static void CheckCredential(List<string> failures, string key, string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (value.Length > maxLength || value.AsSpan().ContainsAny(" \t\r\n"))
        {
            failures.Add($"{key} must be a single non-empty value of at most {maxLength} characters");
        }
    }
}
