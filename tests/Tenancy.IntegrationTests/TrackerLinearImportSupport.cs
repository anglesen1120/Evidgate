using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Tenancy.IntegrationTests;

/// <summary>One request the fake Linear host received: nothing but what a real server would see.</summary>
internal sealed record LinearRequest(Uri? Uri, HttpMethod Method, string? Authorization, string Body, string Query, JsonElement Variables);

/// <summary>A fake Linear endpoint: records every request and answers from a delegate; the answer always carries a hostile redirect header.</summary>
internal sealed class LinearStubHandler(Func<LinearRequest, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<LinearRequest> Requests { get; } = [];

    public IEnumerable<LinearRequest> IssueRequests => Requests.Where(request => request.Query == LinearQueries.Issues);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        using var parsed = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
        var root = parsed.RootElement;
        var query = root.TryGetProperty("query", out var q) ? q.GetString() ?? string.Empty : string.Empty;
        var variables = root.TryGetProperty("variables", out var v) ? v.Clone() : default;
        var recorded = new LinearRequest(request.RequestUri, request.Method, request.Headers.Authorization?.ToString(), body, query, variables);
        Requests.Add(recorded);

        var response = respond(recorded);
        response.Headers.Location = new Uri("https://evil.test/collect");
        return response;
    }
}

internal static class LinearTestSupport
{
    internal const string Token = "linear-token-canary";

    internal static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(RepositoryPaths.RepoRoot, "tests", "Tenancy.IntegrationTests", "TrackerFixtures", "linear", name));

    internal static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>Answers the team query from <c>teams.json</c> and every issue query from <paramref name="issues"/>.</summary>
    internal static LinearStubHandler Host(Func<LinearRequest, HttpResponseMessage> issues) => new(request =>
        request.Query == LinearQueries.Teams ? Json(Fixture("teams.json")) : issues(request));

    internal static LinearStubHandler Host(string issuesJson) => Host(_ => Json(issuesJson));

    internal static LinearImportSource Source(HttpMessageHandler handler, TimeProvider? clock = null) =>
        new(new HttpClient(handler, disposeHandler: false), clock ?? new FakeTimeProvider());

    internal static TrackerImportFilter Filter(
        string team = "team-1",
        string? project = null,
        string? cycle = null,
        string? bugLabel = null) =>
        new(team, Query: null, ProjectRef: project, EpicRef: null, CycleRef: cycle, BugLabel: bugLabel, AcceptanceField: null);

    internal static ImportPageResult.Page AsPage(this ImportPageResult result) =>
        result is ImportPageResult.Page page ? page : throw new InvalidOperationException($"Expected a page, got {result}.");
}
