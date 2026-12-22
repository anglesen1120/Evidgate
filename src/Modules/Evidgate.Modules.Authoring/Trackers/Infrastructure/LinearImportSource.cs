using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Pipeline.Serialization;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// Reads Linear teams and issues over one fixed GraphQL endpoint. Every request is a constant query text with its
/// choices in <c>variables</c>; no URL, cursor or link from an answer is ever followed.
/// </summary>
/// <param name="http">The guarded client registered by <see cref="LinearImportRegistration"/>.</param>
/// <param name="clock">The clock the page deadline and a dated <c>Retry-After</c> are measured on.</param>
internal sealed class LinearImportSource(HttpClient http, TimeProvider clock) : ITrackerImportSource
{
    /// <summary>The largest answer read, in bytes; a longer body is refused unread.</summary>
    internal const int MaxResponseBytes = 8 * 1024 * 1024;

    /// <summary>The most team pages read when listing; 500 teams is far beyond a real workspace.</summary>
    internal const int MaxTeamPages = 10;

    /// <summary>Maps one issue node; replaced only by tests to inject a mapper failure.</summary>
    internal IssueMapper Mapper { get; init; } = LinearIssueMapper.TryMap;

    // Matches the Jira cursor bound so one wrapper cursor budget covers both providers.
    private const int MaxCursorLength = 2048;
    private static readonly Uri GraphQlUri = new("https://api.linear.app/graphql");

    // The last (token, resource) pair this instance validated against the team list, so pages of one run read it once.
    private ValidatedTeam? _validated;

    /// <inheritdoc />
    public TrackerProvider Provider => TrackerProvider.Linear;

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrackerResource>?> ListResourcesAsync(string accessToken, CancellationToken cancellationToken)
    {
        var (teams, _) = await ListTeamsAsync(accessToken, cancellationToken).ConfigureAwait(false);
        return teams;
    }

    /// <inheritdoc />
    public async Task<ImportPageResult> FetchPageAsync(
        string accessToken,
        TrackerImportFilter filter,
        string? cursor,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        // Linear has no free-text search; silently ignoring a query would import a different set than the user asked for.
        if (filter.Query is not null)
        {
            return new ImportPageResult.Failed("invalid_filter");
        }

        // Same pre-request bound as Jira: an oversized caller cursor is refused before any provider call.
        if (cursor is { Length: > MaxCursorLength })
        {
            return new ImportPageResult.Failed("invalid_cursor");
        }

        // The team is checked against a fresh answer on the first page, and again for any new token or team.
        var print = TrackerImportHttp.TokenFingerprint(accessToken);
        if (_validated is not { } validated
            || !string.Equals(validated.TokenPrint, print, StringComparison.Ordinal)
            || !string.Equals(validated.ResourceId, filter.ResourceId, StringComparison.Ordinal))
        {
            _validated = null;
            var (teams, problem) = await ListTeamsAsync(accessToken, cancellationToken).ConfigureAwait(false);
            if (teams is null)
            {
                return problem ?? new ImportPageResult.Failed("unavailable");
            }

            if (!teams.Any(team => string.Equals(team.Id, filter.ResourceId, StringComparison.Ordinal)))
            {
                return new ImportPageResult.Failed("resource_not_offered");
            }

            _validated = new ValidatedTeam(print, filter.ResourceId);
        }

        var variables = new Dictionary<string, object?> { ["after"] = cursor, ["filter"] = LinearQueries.IssueFilter(filter) };
        var (document, failure) = await PostAsync(accessToken, LinearQueries.Issues, variables, cancellationToken).ConfigureAwait(false);
        using (document)
        {
            return document is null
                ? failure ?? new ImportPageResult.Failed("unavailable")
                : ReadPage(document.RootElement, filter.BugLabel, cursor);
        }
    }

    private sealed record ValidatedTeam(string TokenPrint, string ResourceId);

    private async Task<(IReadOnlyList<TrackerResource>? Teams, ImportPageResult? Problem)> ListTeamsAsync(
        string accessToken,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(accessToken);

        var teams = new List<TrackerResource>();
        string? after = null;
        for (var page = 0; page < MaxTeamPages; page++)
        {
            var (document, failure) = await PostAsync(
                accessToken, LinearQueries.Teams, new Dictionary<string, object?> { ["after"] = after }, cancellationToken).ConfigureAwait(false);
            using (document)
            {
                if (document is null)
                {
                    return (null, failure);
                }

                if (!TryReadTeams(document.RootElement, teams, after, out var next))
                {
                    return (null, new ImportPageResult.Failed("invalid_response"));
                }

                if (next is null)
                {
                    return (teams, null);
                }

                after = next;
            }
        }

        // More teams than the page cap: the list is not complete, so no team is vouched for.
        return (null, new ImportPageResult.Failed("invalid_response"));
    }

    private static bool TryReadTeams(JsonElement root, List<TrackerResource> teams, string? current, out string? next)
    {
        next = null;
        if (!Connection(root, "teams", out var connection) || !PageInfo(connection, current, out next)
            || !connection.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array
            || nodes.GetArrayLength() > LinearQueries.PageSize)
        {
            return false;
        }

        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object
                || !node.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(id.GetString())
                || !node.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            teams.Add(new TrackerResource(id.GetString()!, TrackerImportText.Normalize(name.GetString(), 200)));
        }

        return true;
    }

    private ImportPageResult ReadPage(JsonElement root, string? bugLabel, string? cursor)
    {
        if (!Connection(root, "issues", out var connection) || !PageInfo(connection, cursor, out var next)
            || !connection.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array
            || nodes.GetArrayLength() > LinearQueries.PageSize)
        {
            return new ImportPageResult.Failed("invalid_response");
        }

        var issues = new List<ImportedIssue>(nodes.GetArrayLength());
        var skipped = 0;
        foreach (var node in nodes.EnumerateArray())
        {
            // GetString throws on an unpaired surrogate escape, and a markdown regex can time out on a pathological
            // entry; either way that issue alone is skipped and the rest of the page is kept.
            ImportedIssue? issue;
            try
            {
                if (!Mapper(node, bugLabel, out issue) || issue is null)
                {
                    return new ImportPageResult.Failed("invalid_response");
                }
            }
            catch (InvalidOperationException)
            {
                skipped++;
                continue;
            }
            catch (RegexMatchTimeoutException)
            {
                skipped++;
                continue;
            }

            issues.Add(issue);
        }

        return new ImportPageResult.Page(issues, next, skipped);
    }

    private static bool Connection(JsonElement root, string field, out JsonElement connection)
    {
        connection = default;
        return root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty(field, out connection) && connection.ValueKind == JsonValueKind.Object;
    }

    // The next cursor is returned only when the provider says there is more; a cursor that repeats would loop forever.
    private static bool PageInfo(JsonElement connection, string? current, out string? next)
    {
        next = null;
        if (!connection.TryGetProperty("pageInfo", out var info) || info.ValueKind != JsonValueKind.Object
            || !info.TryGetProperty("hasNextPage", out var more) || more.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        if (more.ValueKind == JsonValueKind.False)
        {
            return true;
        }

        if (!info.TryGetProperty("endCursor", out var end) || end.ValueKind != JsonValueKind.String
            || !TryReadString(end, out var cursor) || cursor is not { Length: > 0 and <= MaxCursorLength }
            || string.Equals(cursor, current, StringComparison.Ordinal))
        {
            return false;
        }

        next = cursor;
        return true;
    }

    // GetString throws on an unpaired \uD800 escape; the caller reports that as an invalid page instead of crashing.
    private static bool TryReadString(JsonElement value, out string? text)
    {
        try
        {
            text = value.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            text = null;
            return false;
        }
    }

    private async Task<(JsonDocument? Document, ImportPageResult? Failure)> PostAsync(
        string accessToken,
        string query,
        Dictionary<string, object?> variables,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, GraphQlUri)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.ParseAdd("application/json");

        // The client timeout stops at the headers; this deadline covers the body read as well.
        using var deadline = new CancellationTokenSource(TrackerImportHttp.PageDeadline, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
            return await ReadAsync(response, linked.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return (null, new ImportPageResult.Failed("unavailable"));
        }
        catch (IOException)
        {
            return (null, new ImportPageResult.Failed("unavailable"));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, new ImportPageResult.Failed("unavailable"));
        }
    }

    private async Task<(JsonDocument? Document, ImportPageResult? Failure)> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return (null, new ImportPageResult.Failed(response.StatusCode == HttpStatusCode.Unauthorized ? "unauthorized" : "forbidden"));
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return (null, Throttled(response));
        }

        // Linear answers a rate limit as a 400 with a RATELIMITED error, so a 400 body is read before it is called an outage.
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.BadRequest)
        {
            return (null, new ImportPageResult.Failed("unavailable"));
        }

        var body = await BoundedHttpBody.ReadJsonAsync(response.Content, MaxResponseBytes, requireObject: true, token).ConfigureAwait(false);
        if (body.Status != BoundedBodyStatus.Ok)
        {
            return (null, new ImportPageResult.Failed("invalid_response"));
        }

        var document = body.Document!;
        var failure = ErrorOutcome(document.RootElement, response);
        if (failure is null && response.IsSuccessStatusCode)
        {
            return (document, null);
        }

        document.Dispose();
        return (null, failure ?? new ImportPageResult.Failed("unavailable"));
    }

    // A GraphQL errors array fails the whole answer: partial data next to errors is not trusted.
    private ImportPageResult? ErrorOutcome(JsonElement root, HttpResponseMessage response)
    {
        if (!root.TryGetProperty("errors", out var errors) || errors.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var unauthorized = false;
        var forbidden = false;
        if (errors.ValueKind == JsonValueKind.Array)
        {
            foreach (var error in errors.EnumerateArray())
            {
                switch (ErrorCode(error))
                {
                    case "RATELIMITED":
                        return Throttled(response);
                    case "AUTHENTICATION_ERROR":
                        unauthorized = true;
                        break;
                    case "FORBIDDEN":
                        forbidden = true;
                        break;
                }
            }
        }

        return new ImportPageResult.Failed(unauthorized ? "unauthorized" : forbidden ? "forbidden" : "invalid_response");
    }

    private static string? ErrorCode(JsonElement error) =>
        error.ValueKind == JsonValueKind.Object
        && error.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object
        && extensions.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
            ? code.GetString()
            : null;

    private ImportPageResult.Throttled Throttled(HttpResponseMessage response) =>
        new(TrackerImportHttp.RetryAfter(response.Headers, clock));

    /// <summary>Maps one provider node to an issue; false when the node is not the expected shape.</summary>
    /// <param name="node">One element of <c>data.issues.nodes</c>.</param>
    /// <param name="bugLabel">The caller's bug label, or null for "bug".</param>
    /// <param name="issue">The mapped issue when the result is true.</param>
    internal delegate bool IssueMapper(JsonElement node, string? bugLabel, out ImportedIssue? issue);
}
