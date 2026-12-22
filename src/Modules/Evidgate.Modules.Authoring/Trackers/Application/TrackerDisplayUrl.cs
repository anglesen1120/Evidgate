namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The one rule for a tracker link that leaves the API as display text. A stored url is only a hint of what a sync saw, so
/// it is shown only when it is https, carries no credentials or odd port and names the provider's own host; anything else
/// is dropped rather than rendered as a link. A Linear address ends in a slug made from the title, so only its workspace
/// and key are shown: a title withheld as secret-shaped must not come back through the address.
/// </summary>
internal static class TrackerDisplayUrl
{
    private const string JiraCloud = "jira_cloud";
    private const string Linear = "linear";
    private const int MaxLength = 2048;

    /// <summary>The url when it may be shown for this provider, else null.</summary>
    /// <param name="provider">The wire name of the item's connection provider (<c>jira_cloud</c> or <c>linear</c>).</param>
    /// <param name="url">The stored url, or null.</param>
    internal static string? For(string provider, string? url)
    {
        ArgumentNullException.ThrowIfNull(provider);

        if (string.IsNullOrEmpty(url) || url.Length > MaxLength || url.Any(char.IsWhiteSpace) || url.Any(char.IsControl))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0
            || !uri.IsDefaultPort)
        {
            return null;
        }

        var host = uri.IdnHost;
        return provider switch
        {
            Linear when string.Equals(host, "linear.app", StringComparison.OrdinalIgnoreCase) => WithoutSlug(uri),
            JiraCloud when host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase)
                && host.Length > ".atlassian.net".Length => url,
            _ => null,
        };
    }

    // https://linear.app/{workspace}/issue/{KEY}[/{title-slug}]; any other shape is not shown.
    private static string? WithoutSlug(Uri uri)
    {
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 && parts[1] == "issue"
            ? $"https://linear.app/{parts[0]}/issue/{parts[2]}"
            : null;
    }
}
