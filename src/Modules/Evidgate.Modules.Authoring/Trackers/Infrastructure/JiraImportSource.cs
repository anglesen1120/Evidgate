using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Pipeline.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.AspNetCore.WebUtilities;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// Reads Jira Cloud issues. Every call is a GET to <c>api.atlassian.com</c>: the site list, then the JQL search of a site
/// that list just offered. Nothing a payload says (a <c>self</c> link, a next-page URL, a media URL) is ever requested.
/// </summary>
/// <param name="http">The guarded client registered by <see cref="JiraImportRegistration"/>.</param>
/// <param name="clock">The clock the deadline and a <c>Retry-After</c> date are measured on.</param>
internal sealed class JiraImportSource(HttpClient http, TimeProvider clock) : ITrackerImportSource
{
    /// <summary>The largest site-list response read, in bytes.</summary>
    internal const int MaxResourceBytes = 64 * 1024;

    /// <summary>The largest search page read, in bytes; a longer body is refused unread.</summary>
    internal const int MaxPageBytes = 8 * 1024 * 1024;

    /// <summary>Issues asked for per page.</summary>
    internal const int PageSize = 50;

    /// <summary>The longest cursor taken from a caller or a payload.</summary>
    internal const int MaxCursorLength = 2048;

    private const string ResourcesUrl = "https://api.atlassian.com/oauth/token/accessible-resources";
    private const int MaxJqlLength = 4000;
    private const int MaxTokenLength = 4096;
    private const int MaxSites = 100;
    private const string ReadScope = "read:jira-work";

    // The last (token, resource) pair this instance validated against the site list, so pages of one run read it once.
    private ValidatedSite? _validated;

    /// <inheritdoc />
    public TrackerProvider Provider => TrackerProvider.JiraCloud;

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrackerResource>?> ListResourcesAsync(string accessToken, CancellationToken cancellationToken)
    {
        var sites = await ReadSitesAsync(accessToken, cancellationToken).ConfigureAwait(false);
        return sites.Sites?.Select(site => new TrackerResource(site.Id, site.Name)).ToList();
    }

    /// <inheritdoc />
    public async Task<ImportPageResult> FetchPageAsync(
        string accessToken,
        TrackerImportFilter filter,
        string? cursor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        if (!JiraShapes.IsCloudId(filter.ResourceId))
        {
            return new ImportPageResult.Failed("resource_not_offered");
        }

        if (!TryBuildQuery(filter, out var jql, out var field))
        {
            return new ImportPageResult.Failed("invalid_filter");
        }

        if (cursor is { Length: > MaxCursorLength })
        {
            return new ImportPageResult.Failed("invalid_cursor");
        }

        try
        {
            // The cloud id reaches a URL only after the provider's fresh answer offered it, and as that answer spelled it.
            var site = CachedSite(accessToken, filter.ResourceId);
            if (site is null)
            {
                _validated = null;
                var sites = await ReadSitesAsync(accessToken, cancellationToken).ConfigureAwait(false);
                if (sites.Sites is null)
                {
                    return sites.Stop ?? new ImportPageResult.Failed("unavailable");
                }

                site = sites.Sites.Find(item => string.Equals(item.Id, filter.ResourceId, StringComparison.OrdinalIgnoreCase));
                if (site is null)
                {
                    return new ImportPageResult.Failed("resource_not_offered");
                }

                _validated = new ValidatedSite(TrackerImportHttp.TokenFingerprint(accessToken), filter.ResourceId, site);
            }

            var reply = await GetAsync(SearchUri(site.Id, jql, field, cursor), accessToken, MaxPageBytes, requireObject: true, cancellationToken)
                .ConfigureAwait(false);
            if (reply.Document is null)
            {
                return reply.Stop ?? new ImportPageResult.Failed("unavailable");
            }

            using (reply.Document)
            {
                return ParsePage(reply.Document.RootElement, field, site.BrowseBase, cursor);
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return new ImportPageResult.Failed("invalid_response");
        }
    }

    // The caller's JQL is used as written; the project and epic choices are built from validated keys, never from free text.
    private static bool TryBuildQuery(TrackerImportFilter filter, out string jql, out string? field)
    {
        jql = string.Empty;
        field = null;
        if (!string.IsNullOrEmpty(filter.AcceptanceField))
        {
            if (!JiraShapes.IsCustomFieldId(filter.AcceptanceField))
            {
                return false;
            }

            field = filter.AcceptanceField;
        }

        var hasChoice = !string.IsNullOrEmpty(filter.ProjectRef) || !string.IsNullOrEmpty(filter.EpicRef);
        if (!string.IsNullOrWhiteSpace(filter.Query))
        {
            jql = filter.Query.Trim();
            return !hasChoice && jql.Length <= MaxJqlLength && IsCleanText(jql);
        }

        var clauses = new List<string>();
        if (!string.IsNullOrEmpty(filter.ProjectRef))
        {
            clauses.Add($"project = \"{filter.ProjectRef}\"");
        }

        if (!string.IsNullOrEmpty(filter.EpicRef))
        {
            clauses.Add($"parent = \"{filter.EpicRef}\"");
        }

        if (clauses.Count == 0
            || (!string.IsNullOrEmpty(filter.ProjectRef) && !JiraShapes.IsProjectKey(filter.ProjectRef))
            || (!string.IsNullOrEmpty(filter.EpicRef) && !JiraShapes.IsIssueKey(filter.EpicRef)))
        {
            return false;
        }

        jql = string.Join(" AND ", clauses) + " ORDER BY key ASC";
        return true;
    }

    private static bool IsCleanText(string text)
    {
        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(text);
        }
        catch (EncoderFallbackException)
        {
            return false;
        }

        return !text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'));
    }

    private static Uri SearchUri(string cloudId, string jql, string? field, string? cursor)
    {
        var query = new Dictionary<string, string?>
        {
            ["jql"] = jql,
            ["fields"] = JiraIssueMapper.RequestedFields(field),
            ["maxResults"] = PageSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (!string.IsNullOrEmpty(cursor))
        {
            query["nextPageToken"] = cursor;
        }

        return new Uri(QueryHelpers.AddQueryString($"https://api.atlassian.com/ex/jira/{cloudId}/rest/api/3/search/jql", query));
    }

    private static ImportPageResult ParsePage(JsonElement root, string? field, string? browseBase, string? cursor)
    {
        if (!root.TryGetProperty("issues", out var hits) || hits.ValueKind != JsonValueKind.Array || hits.GetArrayLength() > PageSize * 2)
        {
            return new ImportPageResult.Failed("invalid_response");
        }

        var issues = new List<ImportedIssue>(hits.GetArrayLength());
        var skipped = 0;
        foreach (var hit in hits.EnumerateArray())
        {
            // GetString throws on an unpaired \uD800 escape, and a markdown regex can time out on a pathological
            // entry; either way that issue alone is skipped and the rest of the page is kept.
            ImportedIssue? issue;
            try
            {
                issue = JiraIssueMapper.Map(hit, field, browseBase);
            }
            catch (Exception exception) when (exception is InvalidOperationException or RegexMatchTimeoutException)
            {
                skipped++;
                continue;
            }

            if (issue is null)
            {
                return new ImportPageResult.Failed("invalid_response");
            }

            issues.Add(issue);
        }

        var isLast = root.TryGetProperty("isLast", out var last) && last.ValueKind == JsonValueKind.True;
        if (isLast || !root.TryGetProperty("nextPageToken", out var token) || token.ValueKind != JsonValueKind.String)
        {
            return new ImportPageResult.Page(issues, null, skipped);
        }

        string next;
        try
        {
            next = token.GetString() ?? string.Empty;
        }
        catch (InvalidOperationException)
        {
            return new ImportPageResult.Failed("invalid_response");
        }

        if (next.Length == 0)
        {
            return new ImportPageResult.Page(issues, null, skipped);
        }

        // A token that repeats the one just sent would loop the caller forever.
        return next.Length > MaxCursorLength || string.Equals(next, cursor, StringComparison.Ordinal)
            ? new ImportPageResult.Failed("invalid_response")
            : new ImportPageResult.Page(issues, next, skipped);
    }

    private Site? CachedSite(string accessToken, string resourceId)
    {
        var validated = _validated;
        return validated is not null
            && string.Equals(validated.ResourceId, resourceId, StringComparison.Ordinal)
            && string.Equals(validated.TokenPrint, TrackerImportHttp.TokenFingerprint(accessToken), StringComparison.Ordinal)
                ? validated.Site
                : null;
    }

    private async Task<SiteReply> ReadSitesAsync(string accessToken, CancellationToken cancellationToken)
    {
        var reply = await GetAsync(new Uri(ResourcesUrl), accessToken, MaxResourceBytes, requireObject: false, cancellationToken)
            .ConfigureAwait(false);
        if (reply.Document is null)
        {
            return new SiteReply(reply.Stop, null);
        }

        using (reply.Document)
        {
            var root = reply.Document.RootElement;
            return root.ValueKind == JsonValueKind.Array
                ? new SiteReply(null, ReadSites(root))
                : new SiteReply(new ImportPageResult.Failed("invalid_response"), null);
        }
    }

    // accessible-resources also lists other Atlassian products on the same grant; only a site the token may read Jira work on counts.
    private static List<Site> ReadSites(JsonElement array)
    {
        var sites = new List<Site>();
        foreach (var item in array.EnumerateArray())
        {
            if (sites.Count >= MaxSites)
            {
                break;
            }

            if (ReadSite(item) is { } site)
            {
                sites.Add(site);
            }
        }

        return sites;
    }

    // A lone surrogate escape in any string of the site makes GetString throw; that site alone is skipped.
    private static Site? ReadSite(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        try
        {
            if (Text(item, "id") is not { } id || !JiraShapes.IsCloudId(id) || !HasReadScope(item))
            {
                return null;
            }

            var name = TrackerImportText.Normalize(Text(item, "name"), 200);
            return new Site(id, name.Length == 0 ? id : name, BrowseBase(Text(item, "url")));
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static bool HasReadScope(JsonElement site)
    {
        if (!site.TryGetProperty("scopes", out var scopes) || scopes.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var scope in scopes.EnumerateArray())
        {
            if (scope.ValueKind == JsonValueKind.String && scope.GetString() == ReadScope)
            {
                return true;
            }
        }

        return false;
    }

    // The display link is built here from the site's own https host; it is never requested.
    private static string? BrowseBase(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && uri.IsDefaultPort
        && uri.AbsolutePath == "/"
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase)
            ? $"https://{uri.IdnHost}"
            : null;

    private async Task<Reply> GetAsync(
        Uri uri,
        string accessToken,
        int maxBytes,
        bool requireObject,
        CancellationToken cancellationToken)
    {
        // A token that cannot be a header value is refused here: the framework's format error would quote it.
        if (!IsUsableToken(accessToken))
        {
            return new Reply(new ImportPageResult.Failed("unauthorized"), null);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var deadline = new CancellationTokenSource(TrackerImportHttp.PageDeadline, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                .ConfigureAwait(false);
            if (Refusal(response) is { } refusal)
            {
                return new Reply(refusal, null);
            }

            var body = await BoundedHttpBody.ReadJsonAsync(response.Content, maxBytes, requireObject, linked.Token)
                .ConfigureAwait(false);
            return body.Status == BoundedBodyStatus.Ok
                ? new Reply(null, body.Document)
                : new Reply(new ImportPageResult.Failed("invalid_response"), null);
        }
        // The body is read inside this try, so a connection cut mid-stream is an outage, not an unhandled exception.
        catch (Exception exception) when (exception is HttpRequestException or IOException or TimeoutException)
        {
            return new Reply(new ImportPageResult.Failed("unavailable"), null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The deadline above, or the client's own timeout: an outage of the provider, not a cancelled caller.
            return new Reply(new ImportPageResult.Failed("unavailable"), null);
        }
    }

    private ImportPageResult? Refusal(HttpResponseMessage response) => response.StatusCode switch
    {
        HttpStatusCode.TooManyRequests => new ImportPageResult.Throttled(TrackerImportHttp.RetryAfter(response.Headers, clock)),
        HttpStatusCode.Unauthorized => new ImportPageResult.Failed("unauthorized"),
        HttpStatusCode.Forbidden => new ImportPageResult.Failed("forbidden"),
        _ when !response.IsSuccessStatusCode => new ImportPageResult.Failed("unavailable"),
        _ => null,
    };

    private static bool IsUsableToken(string token) =>
        token.Length is > 0 and <= MaxTokenLength && token.All(c => c is > ' ' and < '\u007f');

    private static string? Text(JsonElement node, string name) =>
        node.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Site(string Id, string Name, string? BrowseBase);

    private sealed record ValidatedSite(string TokenPrint, string ResourceId, Site Site);

    private sealed record SiteReply(ImportPageResult? Stop, List<Site>? Sites);

    private readonly record struct Reply(ImportPageResult? Stop, JsonDocument? Document);
}
