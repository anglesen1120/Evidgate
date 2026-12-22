namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The one rule for a tracker link that leaves the API as display text. A stored url is only a hint of what a sync saw, so
/// it is shown only when it is https, carries no credentials or odd port and names the provider's own host; anything else
/// is dropped rather than rendered as a link.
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
        var allowed = provider switch
        {
            Linear => string.Equals(host, "linear.app", StringComparison.OrdinalIgnoreCase),
            JiraCloud => host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase) && host.Length > ".atlassian.net".Length,
            _ => false,
        };

        return allowed ? url : null;
    }
}
