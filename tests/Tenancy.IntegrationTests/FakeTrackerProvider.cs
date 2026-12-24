using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One recorded outbound provider call; the fake keeps the body as text so canary scans can read it.</summary>
internal sealed record RecordedTrackerRequest(string Method, string Url, string Body, string? Token);

/// <summary>The body of one issue the fake provider holds.</summary>
internal sealed record FakeTrackerIssue(string ProviderId, string Key, string Title, string Url, string Marker);

/// <summary>
/// The provider side of both trackers: OAuth token exchange, resource listing, issue create, marker lookup and the
/// evidence link. Every call is recorded; failure switches change only the answer after recording.
/// </summary>
internal sealed class FakeTrackerProvider : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly List<RecordedTrackerRequest> _requests = [];
    private readonly List<FakeTrackerIssue> _issues = [];

    public bool WriteScopes { get; set; }

    /// <summary>Answers a write token exchange with the read scope only (a narrowed grant).</summary>
    public bool NarrowWriteScope { get; set; }

    public string JiraReadAccess { get; } = "jira-read-token-" + Guid.NewGuid().ToString("N");

    /// <summary>Jira cloud ids are UUIDs; the client skips a site with any other id.</summary>
    public const string CloudId = "11111111-2222-4333-8444-555555555555";

    public const string OtherCloudId = "99999999-2222-4333-8444-555555555555";

    public string JiraWriteAccess { get; set; } = "jira-write-token-" + Guid.NewGuid().ToString("N");

    public string LinearReadAccess { get; } = "linear-read-token-" + Guid.NewGuid().ToString("N");

    public string LinearWriteAccess { get; set; } = "linear-write-token-" + Guid.NewGuid().ToString("N");

    public Dictionary<string, string> SitesByAccess { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> TeamsByAccess { get; } = new(StringComparer.Ordinal);

    public int CreateStatus { get; set; } = 200;

    public string? CreateRefusalBody { get; set; }

    public bool RecordCreateEvenOnError { get; set; }

    public bool ThrowOnCreate { get; set; }

    public bool HangCreate { get; set; }

    public ManualResetEventSlim? CreateGate { get; set; }

    /// <summary>Runs before a token answer, so a test can act while a consent exchange is in flight.</summary>
    public Func<Task>? BeforeTokenAnswer { get; set; }

    public TaskCompletionSource CreateStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void SeedIssue(FakeTrackerIssue issue)
    {
        lock (_gate)
        {
            _issues.Add(issue);
        }
    }

    public bool FailLink { get; set; }

    public bool RedirectCreate { get; set; }

    public bool IncludeCreatedInImport { get; set; } = true;

    public List<FakeTrackerIssue> Issues
    {
        get { lock (_gate) { return [.. _issues]; } }
    }

    public IReadOnlyList<RecordedTrackerRequest> Requests
    {
        get { lock (_gate) { return [.. _requests]; } }
    }

    public void ResetRequests()
    {
        lock (_gate) { _requests.Clear(); }
    }

    public void SeedIssue(string providerId, string key, string title, string url, string marker)
    {
        lock (_gate) { _issues.Add(new FakeTrackerIssue(providerId, key, title, url, marker)); }
    }

    public void Rename(string providerId, string title)
    {
        lock (_gate)
        {
            var index = _issues.FindIndex(i => i.ProviderId == providerId && i.Key != "LINK");
            if (index >= 0)
            {
                _issues[index] = _issues[index] with { Title = title };
            }
        }
    }

    public bool IsCreate(RecordedTrackerRequest request)
    {
        _ = _gate;
        return (request.Method == "POST" && request.Url.EndsWith("/rest/api/3/issue", StringComparison.Ordinal))
            || (request.Method == "POST" && request.Url.EndsWith("/graphql", StringComparison.Ordinal)
                && request.Body.Contains("issueCreate(", StringComparison.Ordinal));
    }

    public bool IsWrite(RecordedTrackerRequest request) =>
        IsCreate(request)
        || (request.Method == "POST" && request.Url.Contains("/remotelink", StringComparison.Ordinal))
        || request.Body.Contains("attachmentCreate(", StringComparison.Ordinal);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var url = request.RequestUri!.AbsoluteUri;
        var token = request.Headers.Authorization?.Parameter;
        lock (_gate)
        {
            _requests.Add(new RecordedTrackerRequest(request.Method.Method, url, body, token));
        }

        var host = request.RequestUri.Host;
        var path = request.RequestUri.AbsolutePath;

        if (path == "/oauth/token" && request.Method == HttpMethod.Post)
        {
            if (BeforeTokenAnswer is { } pause)
            {
                await pause().ConfigureAwait(false);
            }

            return TokenAnswer(host);
        }

        if (path.EndsWith("/oauth/token/accessible-resources", StringComparison.Ordinal))
        {
            var site = SitesByAccess.GetValueOrDefault(token ?? string.Empty);
            var json = site is null
                ? "[]"
                : $$"""[{"id":"{{site}}","name":"Site {{site}}","url":"https://site.atlassian.net","scopes":["read:jira-work","write:jira-work","offline_access"]}]""";
            return Json(HttpStatusCode.OK, json);
        }

        if (host == "api.atlassian.com")
        {
            return await JiraAsync(request, path, url, body, cancellationToken).ConfigureAwait(false);
        }

        if (host == "api.linear.app")
        {
            return await LinearAsync(request.Method, path, url, body, token, cancellationToken).ConfigureAwait(false);
        }

        return Json(HttpStatusCode.NotFound, "{}");
    }

    private HttpResponseMessage TokenAnswer(string host)
    {
        var jira = host == "auth.atlassian.com";
        var access = jira
            ? (WriteScopes ? JiraWriteAccess : JiraReadAccess)
            : (WriteScopes ? LinearWriteAccess : LinearReadAccess);
        var write = WriteScopes && !NarrowWriteScope;
        var scope = jira
            ? (write ? TrackerProviders.JiraWriteScope : TrackerProviders.JiraScope)
            : (write ? TrackerProviders.LinearWriteScope : TrackerProviders.LinearScope);
        return Json(HttpStatusCode.OK, $$"""
            {"access_token":"{{access}}","refresh_token":"refresh-token","scope":"{{scope}}","expires_in":3600,"token_type":"Bearer"}
            """);
    }

    private async Task<HttpResponseMessage> JiraAsync(
        HttpRequestMessage request, string path, string url, string body, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Post && path.EndsWith("/rest/api/3/issue", StringComparison.Ordinal))
        {
            CreateStarted.TrySetResult();
            CreateGate?.Wait(cancellationToken);

            if (HangCreate)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            if (ThrowOnCreate && CreateStatus is >= 200 and < 300)
            {
                return CreateFailure(HttpStatusCode.BadGateway, "{\"error\":\"lost\"}");
            }

            FakeTrackerIssue? created = null;
            if (CreateStatus is >= 200 and < 300 || RecordCreateEvenOnError)
            {
                using var doc = JsonDocument.Parse(body);
                var fields = doc.RootElement.GetProperty("fields");
                var projectKey = fields.GetProperty("project").GetProperty("key").GetString()!;
                var title = fields.GetProperty("summary").GetString()!;
                var marker = fields.GetProperty("labels")[0].GetString()!;
                lock (_gate)
                {
                    var n = _issues.Count + 1;
                    created = new FakeTrackerIssue((10000 + n).ToString(CultureInfo.InvariantCulture),
                        $"{projectKey}-{n}", title, string.Empty, marker);
                    _issues.Add(created);
                }
            }

            if (RedirectCreate)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://evil.example.test/collect");
                redirect.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                return redirect;
            }

            if (CreateStatus is < 200 or >= 300)
            {
                return CreateFailure((HttpStatusCode)CreateStatus, CreateRefusalBody ?? "{}");
            }

            return Json(HttpStatusCode.Created, $$"""{"id":"{{created!.ProviderId}}","key":"{{created.Key}}"}""");
        }

        if (request.Method == HttpMethod.Get && path.EndsWith("/search/jql", StringComparison.Ordinal))
        {
            var jql = QueryHelpers.ParseQuery(request.RequestUri!.Query)["jql"].ToString();
            var marker = Regex.Match(jql, "labels = \"([^\"]+)\"").Groups[1].Value;
            FakeTrackerIssue? found;
            lock (_gate) { found = _issues.FirstOrDefault(i => i.Marker == marker); }
            var issues = found is null
                ? "[]"
                : "[{\"id\":\"" + found.ProviderId + "\",\"key\":\"" + found.Key + "\",\"fields\":{\"summary\":"
                  + JsonSerializer.Serialize(found.Title) + "}}]";
            return Json(HttpStatusCode.OK, "{\"issues\":" + issues + "}");
        }

        if (path.Contains("/remotelink", StringComparison.Ordinal))
        {
            var issueId = path[(path.IndexOf("/issue/", StringComparison.Ordinal) + 7)..path.IndexOf("/remotelink", StringComparison.Ordinal)];
            var globalId = Uri.UnescapeDataString(QueryValue(request.RequestUri!, "globalId") ?? string.Empty);
            if (request.Method == HttpMethod.Get)
            {
                bool exists;
                lock (_gate) { exists = _issues.Any(i => i.ProviderId == issueId && i.Marker.StartsWith("linked:", StringComparison.Ordinal) && i.Marker == "linked:" + globalId); }
                return exists ? Json(HttpStatusCode.OK, "{}") : Json(HttpStatusCode.NotFound, "{}");
            }

            if (FailLink)
            {
                return Json(HttpStatusCode.InternalServerError, "{}");
            }

            lock (_gate) { _issues.Add(new FakeTrackerIssue(issueId, "LINK", "link", "linked:" + globalId, "linked:" + globalId)); }
            return Json(HttpStatusCode.Created, "{\"id\":\"1\"}");
        }

        return Json(HttpStatusCode.NotFound, "{}");
    }

    private async Task<HttpResponseMessage> LinearAsync(
        HttpMethod method, string path, string url, string body, string? token, CancellationToken cancellationToken)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrEmpty(body) ? "{}" : body);
        var query = doc.RootElement.TryGetProperty("query", out var q) ? q.GetString() ?? string.Empty : string.Empty;
        var variables = doc.RootElement.TryGetProperty("variables", out var v) ? v : default;

        if (path == "/graphql" && query.Contains("teams", StringComparison.Ordinal))
        {
            var team = TeamsByAccess.GetValueOrDefault(token ?? string.Empty);
            var teamNodes = team is null ? "[]" : "[{\"id\":\"" + team + "\",\"name\":\"Team " + team + "\"}]";
            return Json(HttpStatusCode.OK,
                "{\"data\":{\"teams\":{\"nodes\":" + teamNodes + ",\"pageInfo\":{\"hasNextPage\":false,\"endCursor\":null}}}}");
        }

        if (path == "/graphql" && query.Contains("issueCreate", StringComparison.Ordinal))
        {
            CreateStarted.TrySetResult();
            CreateGate?.Wait(cancellationToken);

            if (HangCreate)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            FakeTrackerIssue? created = null;
            if (CreateStatus is >= 200 and < 300 || RecordCreateEvenOnError)
            {
                var input = variables.GetProperty("input");
                var id = input.GetProperty("id").GetString()!;
                var title = input.GetProperty("title").GetString()!;
                lock (_gate)
                {
                    var n = _issues.Count + 1;
                    created = new FakeTrackerIssue(id, $"ENG-{n}", title,
                        $"https://linear.app/team/issue/ENG-{n}", id);
                    _issues.Add(created);
                }
            }

            if (RedirectCreate)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://evil.example.test/collect");
                return redirect;
            }

            if (CreateStatus is < 200 or >= 300)
            {
                return Json((HttpStatusCode)CreateStatus, CreateRefusalBody ?? "{}");
            }

            return Json(HttpStatusCode.OK,
                "{\"data\":{\"issueCreate\":{\"success\":true,\"issue\":{\"id\":\"" + created!.ProviderId
                + "\",\"identifier\":\"" + created.Key + "\",\"title\":" + JsonSerializer.Serialize(created.Title) + "}}}}");
        }

        if (path == "/graphql" && query.Contains("attachmentsForURL", StringComparison.Ordinal))
        {
            var target = QueryVariablesString(variables, "url");
            string linkNodes;
            lock (_gate)
            {
                linkNodes = string.Join(',', _issues.Where(i => i.Marker == "linked:" + target && i.Key == "LINK")
                    .Select(i => "{\"issue\":{\"id\":\"" + i.ProviderId + "\"}}"));
            }

            return Json(HttpStatusCode.OK, "{\"data\":{\"attachmentsForURL\":{\"nodes\":[" + linkNodes + "]}}}");
        }

        if (path == "/graphql" && query.Contains("attachmentCreate", StringComparison.Ordinal))
        {
            if (FailLink)
            {
                return Json(HttpStatusCode.InternalServerError, "{}");
            }

            var input = variables.GetProperty("input");
            var issueId = input.GetProperty("issueId").GetString()!;
            var link = input.GetProperty("url").GetString()!;
            lock (_gate) { _issues.Add(new FakeTrackerIssue(issueId, "LINK", "link", link, "linked:" + link)); }
            return Json(HttpStatusCode.OK, "{\"data\":{\"attachmentCreate\":{\"success\":true}}}");
        }

        if (path == "/graphql" && variables.ValueKind == JsonValueKind.Object
            && variables.TryGetProperty("id", out var idProp))
        {
            var id = idProp.GetString();
            FakeTrackerIssue? found;
            lock (_gate) { found = _issues.FirstOrDefault(i => i.ProviderId == id && i.Key != "LINK"); }
            if (found is null)
            {
                return Json(HttpStatusCode.OK, "{\"data\":{\"issue\":null}}");
            }

            return Json(HttpStatusCode.OK,
                "{\"data\":{\"issue\":{\"id\":\"" + found.ProviderId + "\",\"identifier\":\"" + found.Key
                + "\",\"title\":" + JsonSerializer.Serialize(found.Title) + ",\"url\":\"" + found.Url + "\"}}}");
        }

        // The issue page an import reads.
        var nodes = new List<string>();
        if (IncludeCreatedInImport)
        {
            List<FakeTrackerIssue> all;
            lock (_gate) { all = [.. _issues.Where(i => i.Key != "LINK")]; }
            foreach (var issue in all)
            {
                nodes.Add($$"""
                    {"id":"{{issue.ProviderId}}","identifier":"{{issue.Key}}","title":{{JsonSerializer.Serialize(issue.Title)}},
                     "description":null,"url":"{{issue.Url}}","state":{"type":"unstarted"},
                     "labels":{"nodes":[{"name":"bug"}]},"parent":null,"children":null}
                    """);
            }
        }

        return Json(HttpStatusCode.OK,
            "{\"data\":{\"issues\":{\"nodes\":[" + string.Join(',', nodes)
            + "],\"pageInfo\":{\"hasNextPage\":false,\"endCursor\":null}}}}");
    }

    private static string? QueryValue(Uri uri, string name) =>
        QueryHelpers.ParseQuery(uri.Query).TryGetValue(name, out var value) ? value.ToString() : null;

    private static string? QueryVariablesString(JsonElement variables, string name) =>
        variables.ValueKind == JsonValueKind.Object && variables.TryGetProperty(name, out var value)
            ? value.GetString()
            : null;

    private HttpResponseMessage CreateFailure(HttpStatusCode status, string body)
    {
        if (ThrowOnCreate)
        {
            throw new HttpRequestException("connection lost");
        }

        return Json(status, body);
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public override string ToString() => nameof(FakeTrackerProvider);
}
