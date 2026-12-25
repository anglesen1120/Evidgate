using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Catalog.Domain;

namespace Evidgate.Modules.Catalog.Application;

/// <summary>
/// The secret-free rules of 03.2.1 AC8 over an environment document that already passed its schema. Typed, not a generic
/// walk: a base URL must be a plain http(s) URL without userinfo, query or fragment (a credential hides in all three),
/// map keys are held to the same key and value shapes as variant keys, and the names in <c>secrets[]</c> must look like
/// names, not like the secrets themselves. A rejected key is never echoed.
/// </summary>
internal static class EnvironmentSecretCheck
{
    private const string Root = "/environment_requirements";

    /// <summary>Adds one detail per refused field of <paramref name="environment"/>.</summary>
    /// <param name="environment">The schema-validated environment requirements object.</param>
    /// <param name="details">Receives the details.</param>
    public static void Check(JsonElement environment, List<ErrorDetail> details)
    {
        if (environment.TryGetProperty("base_urls", out var urls))
        {
            CheckBaseUrls(urls, details);
        }

        if (environment.TryGetProperty("dependency_versions", out var versions))
        {
            CheckDependencyVersions(versions, details);
        }

        if (environment.TryGetProperty("warm_up", out var warm))
        {
            CheckWarmUp(warm, details);
        }

        if (environment.TryGetProperty("fixtures", out var requiredFixtures))
        {
            CheckFixtures(requiredFixtures, details);
        }

        if (environment.TryGetProperty("secrets", out var names))
        {
            CheckSecretNames(names, details);
        }
    }

    private static void CheckBaseUrls(JsonElement urls, List<ErrorDetail> details)
    {
        var position = 0;
        foreach (var entry in urls.EnumerateObject())
        {
            position++;
            var path = $"{Root}/base_urls/#{position}";
            CheckKey(entry.Name, path, details);
            var text = SafeString(entry.Value);
            if (text is null || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https")
                || !string.IsNullOrEmpty(uri.UserInfo)
                || !string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment)
                || text.Contains('@', StringComparison.Ordinal)
                || !TextRules.IsClean(text))
            {
                details.Add(new ErrorDetail(path, "secret_value"));
            }
            else if (SecretShape.ValueLooksSecret(text) || CatalogSecretRule.UrlPathCarriesSecret(uri))
            {
                details.Add(new ErrorDetail(path, "secret_value"));
            }
        }
    }

    private static void CheckDependencyVersions(JsonElement versions, List<ErrorDetail> details)
    {
        var position = 0;
        foreach (var entry in versions.EnumerateObject())
        {
            position++;
            var path = $"{Root}/dependency_versions/#{position}";
            CheckKey(entry.Name, path, details);
            var text = SafeString(entry.Value);
            if (text is null || !TextRules.IsClean(text)
                || SecretShape.ValueLooksSecret(text)
                || CatalogSecretRule.NameCarriesSecret(text))
            {
                details.Add(new ErrorDetail(path, "secret_value"));
            }
        }
    }

    private static void CheckWarmUp(JsonElement warm, List<ErrorDetail> details)
    {
        if (!warm.TryGetProperty("path", out var warmPath))
        {
            return;
        }

        var text = SafeString(warmPath);
        if (text is null || !text.StartsWith('/') || text.AsSpan().IndexOfAny('?', '#', '@') >= 0 || !TextRules.IsClean(text)
            || SecretShape.ValueLooksSecret(text)
            || CatalogSecretRule.NameCarriesSecret(text))
        {
            details.Add(new ErrorDetail($"{Root}/warm_up/path", "secret_value"));
        }
    }

    // A fixture requirement names a fixture of this project: the name is a key, so the secret-shape rule applies.
    private static void CheckFixtures(JsonElement fixtures, List<ErrorDetail> details)
    {
        var position = 0;
        foreach (var entry in fixtures.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("name", out var nameValue)
                && SafeString(nameValue) is { } name && CatalogSecretRule.NameCarriesSecret(name))
            {
                details.Add(new ErrorDetail($"{Root}/fixtures/{position}/name", "secret_value"));
            }

            position++;
        }
    }

    private static void CheckSecretNames(JsonElement names, List<ErrorDetail> details)
    {
        var position = 0;
        foreach (var name in names.EnumerateArray())
        {
            var text = SafeString(name);
            if (text is null || SecretShape.SecretNameLooksLikeValue(text))
            {
                details.Add(new ErrorDetail($"{Root}/secrets/{position}", "secret_value"));
            }

            position++;
        }
    }

    private static void CheckKey(string key, string path, List<ErrorDetail> details)
    {
        if (!TextRules.IsClean(key) || SecretShape.KeyLooksSecret(key) || SecretShape.ValueLooksSecret(key))
        {
            details.Add(new ErrorDetail(path, "secret_key"));
        }
    }

    private static string? SafeString(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null; // an escaped lone surrogate
        }
    }
}
