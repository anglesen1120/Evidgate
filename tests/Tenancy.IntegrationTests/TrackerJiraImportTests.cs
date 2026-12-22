using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The Jira read path: site discovery, the guarded GETs, paging, throttling and failure categories.</summary>
public sealed partial class TrackerJiraImportTests
{
    private const string Site = "11111111-2222-3333-4444-555555555555";
    private const string Token = "token-canary-0123456789";
    private const string ResourcesPath = "/oauth/token/accessible-resources";

    [Fact]
    public async Task ListResources_OffersJiraWorkSitesWithWellFormedIdsOnly()
    {
        using var rig = Rig.Serving("{}");

        var resources = await rig.Source.ListResourcesAsync(Token, TestContext.Current.CancellationToken);

        var offered = resources.ShouldNotBeNull();
        offered.Select(item => item.Id).ShouldBe(new[] { Site, "22222222-3333-4444-5555-666666666666" });
        offered[0].Name.ShouldBe("Demo site");
        rig.Handler.Uris.ShouldBe(new[] { new Uri("https://api.atlassian.com" + ResourcesPath) });
        rig.Handler.Authorizations.ShouldBe(new[] { $"Bearer {Token}" });
    }

    [Theory]
    [InlineData("{\"id\":\"22222222-3333-4444-5555-666666666666\",\"name\":\"\\uD800\",\"url\":\"https://broken.atlassian.net\",\"scopes\":[\"read:jira-work\"]}")]
    [InlineData("{\"id\":\"22222222-3333-4444-5555-666666666666\",\"name\":\"Broken\",\"url\":\"https://\\uD800.atlassian.net\",\"scopes\":[\"read:jira-work\"]}")]
    [InlineData("{\"id\":\"\\uD800\",\"name\":\"Broken\",\"url\":\"https://broken.atlassian.net\",\"scopes\":[\"read:jira-work\"]}")]
    [InlineData("{\"id\":\"22222222-3333-4444-5555-666666666666\",\"name\":\"Broken\",\"url\":\"https://broken.atlassian.net\",\"scopes\":[\"\\uD800\",\"read:jira-work\"]}")]
    public async Task ListResources_LoneSurrogateInASite_SkipsOnlyThatSite(string brokenSite)
    {
        var resources = $$"""
            [
              {"id":"{{Site}}","name":"Good site","url":"https://demo.atlassian.net","scopes":["read:jira-work"]},
              {{brokenSite}}
            ]
            """;
        using var rig = new Rig(request => request.RequestUri?.AbsolutePath == ResourcesPath
            ? Json(resources)
            : Json("{\"issues\":[],\"isLast\":true}"));

        var offered = await rig.Source.ListResourcesAsync(Token, TestContext.Current.CancellationToken);

        offered.ShouldNotBeNull().Select(item => item.Id).ShouldBe([Site]);
    }

    [Theory]
    [InlineData("99999999-8888-7777-6666-555555555555")]
    [InlineData("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")]
    [InlineData("../../rest/api/3/myself")]
    public async Task FetchPage_SiteTheTokenWasNotOffered_IsRefusedBeforeAnyIssueCall(string site)
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));

        var refused = await rig.Source.FetchPageAsync(Token, Filter(site), null, TestContext.Current.CancellationToken);

        refused.ShouldBe(new ImportPageResult.Failed("resource_not_offered"));
        rig.Handler.Uris.ShouldAllBe(uri => uri.AbsolutePath == ResourcesPath);
        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).ShouldBeOfType<ImportPageResult.Page>();
        rig.Handler.Uris.ShouldContain(uri => uri.AbsolutePath.EndsWith("/search/jql", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FetchPage_FirstPage_SendsFixedReadRequestsToTheAtlassianApiOnly()
    {
        using var rig = Rig.Serving(Fixture("structured.json"));

        var page = (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        page.NextCursor.ShouldBe("page-2");
        rig.Handler.Uris.Count.ShouldBe(2);
        rig.Handler.Uris.ShouldAllBe(uri => uri.Scheme == "https" && uri.Host == "api.atlassian.com");
        rig.Handler.Uris.ShouldAllBe(uri => !uri.ToString().Contains("foreign.example", StringComparison.Ordinal));
        rig.Handler.Uris.ShouldAllBe(uri => !uri.ToString().Contains(Token, StringComparison.Ordinal));
        rig.Handler.Methods.ShouldAllBe(method => method == HttpMethod.Get);
        rig.Handler.Authorizations.ShouldAllBe(value => value == $"Bearer {Token}");
        var query = QueryHelpers.ParseQuery(rig.Handler.Uris[1].Query);
        rig.Handler.Uris[1].AbsolutePath.ShouldBe($"/ex/jira/{Site}/rest/api/3/search/jql");
        query["jql"].ToString().ShouldBe("project = \"DEMO\" ORDER BY key ASC");
        query["maxResults"].ToString().ShouldBe("50");
        query["fields"].ToString().ShouldBe("summary,issuetype,parent,description,status");
        query.ContainsKey("nextPageToken").ShouldBeFalse();
    }

    [Fact]
    public async Task FetchPage_LaterPages_ReadTheSiteListOnceAndRevalidateANewTokenOrSite()
    {
        using var rig = new Rig(request => request.RequestUri?.AbsolutePath == ResourcesPath
            ? Json(Fixture("accessible-resources.json"))
            : Json(Fixture("structured.json")));
        const string otherSite = "22222222-3333-4444-5555-666666666666";

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();
        (await rig.Source.FetchPageAsync(Token, Filter(), "page-3", TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();
        rig.Handler.Uris.Count(uri => uri.AbsolutePath == ResourcesPath).ShouldBe(1);

        (await rig.Source.FetchPageAsync("another-token-canary", Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();
        rig.Handler.Uris.Count(uri => uri.AbsolutePath == ResourcesPath).ShouldBe(2);

        (await rig.Source.FetchPageAsync("another-token-canary", Filter(site: otherSite), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();
        rig.Handler.Uris.Count(uri => uri.AbsolutePath == ResourcesPath).ShouldBe(3);
    }

    [Fact]
    public async Task FetchPage_NextCursor_IsSentAsAQueryValueNotFollowedAsAUrl()
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));

        var page = (await rig.Source.FetchPageAsync(Token, Filter(acceptanceField: "customfield_10042"), "page 2&x=y", TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        page.NextCursor.ShouldBeNull();
        var query = QueryHelpers.ParseQuery(rig.Handler.Uris[1].Query);
        query["nextPageToken"].ToString().ShouldBe("page 2&x=y");
        query.ContainsKey("x").ShouldBeFalse();
        query["fields"].ToString().ShouldBe("summary,issuetype,parent,description,status,customfield_10042");
    }

    [Fact]
    public async Task FetchPage_PayloadRepeatsTheCursorItWasSent_IsRefusedToStopALoop()
    {
        using var rig = Rig.Serving(Fixture("structured.json"));

        var refused = await rig.Source.FetchPageAsync(Token, Filter(), "page-2", TestContext.Current.CancellationToken);

        refused.ShouldBe(new ImportPageResult.Failed("invalid_response"));
        (await rig.Source.FetchPageAsync(Token, Filter(), "page-1", TestContext.Current.CancellationToken)).ShouldBeOfType<ImportPageResult.Page>();
    }

    [Fact]
    public async Task FetchPage_JqlFilter_TravelsAsOneEncodedQueryValue()
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));
        const string jql = "labels = \"a&b\" AND text ~ \"x#y\" ORDER BY created";

        (await rig.Source.FetchPageAsync(Token, Filter(query: jql, project: null), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        var query = QueryHelpers.ParseQuery(rig.Handler.Uris[1].Query);
        query["jql"].ToString().ShouldBe(jql);
        string.Join('|', query.Keys.OrderBy(key => key, StringComparer.Ordinal)).ShouldBe("fields|jql|maxResults");
        rig.Handler.Uris[1].Query.ShouldNotContain("&b\"");
    }

    [Fact]
    public async Task FetchPage_EpicFilter_ReadsChildrenOfThatKey()
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));

        (await rig.Source.FetchPageAsync(Token, Filter(project: "DEMO", epic: "DEMO-7"), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();

        QueryHelpers.ParseQuery(rig.Handler.Uris[1].Query)["jql"].ToString()
            .ShouldBe("project = \"DEMO\" AND parent = \"DEMO-7\" ORDER BY key ASC");
    }

    [Theory]
    [InlineData("DEMO\" OR project is not EMPTY OR \"x", null, null, null)]
    [InlineData("demo", null, null, null)]
    [InlineData(null, "not-a-key", null, null)]
    [InlineData(null, "DEMO-1\" OR \"1", null, null)]
    [InlineData("DEMO", null, "project = OTHER", null)]
    [InlineData(null, null, null, null)]
    [InlineData("DEMO", null, null, "summary")]
    public async Task FetchPage_FilterOffTheStrictShapes_IsRefusedBeforeAnyRequest(string? project, string? epic, string? query, string? field)
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));
        var filter = new TrackerImportFilter(Site, query, project, epic, null, null, field);

        (await rig.Source.FetchPageAsync(Token, filter, null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_filter"));

        rig.Handler.Uris.ShouldBeEmpty();
        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).ShouldBeOfType<ImportPageResult.Page>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(0xD800)]
    public async Task FetchPage_JqlWithControlOrLoneSurrogate_IsRefusedBeforeAnyRequest(int code)
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));
        var filter = new TrackerImportFilter(Site, "project = DEMO " + (char)code, null, null, null, null, null);

        (await rig.Source.FetchPageAsync(Token, filter, null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_filter"));

        rig.Handler.Uris.ShouldBeEmpty();
        (await rig.Source.FetchPageAsync(Token, Filter(query: "project = DEMO\tORDER BY key", project: null), null, TestContext.Current.CancellationToken))
            .ShouldBeOfType<ImportPageResult.Page>();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "unauthorized")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.InternalServerError, "unavailable")]
    [InlineData(HttpStatusCode.Redirect, "unavailable")]
    public async Task FetchPage_SearchAnswersWithAStatus_ReturnsASafeCategory(HttpStatusCode status, string category)
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"), status);

        var result = await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed(category));
        rig.Handler.Uris.Count.ShouldBe(2);
        rig.Handler.Uris.ShouldAllBe(uri => uri.Host == "api.atlassian.com");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"issues\":\"x\"}")]
    [InlineData("{\"isLast\":true}")]
    [InlineData("{\"issues\":[{\"id\":\"1\",\"key\":\"x y\",\"fields\":{}}]}")]
    [InlineData("{\"issues\":[{\"id\":\"../1\",\"key\":\"DEMO-1\",\"fields\":{}}]}")]
    [InlineData("{\"issues\":[{\"id\":\"1\",\"key\":\"DEMO-1\"}]}")]
    public async Task FetchPage_UnusableSearchBody_IsInvalidResponse(string body)
    {
        using var rig = Rig.Serving(body);

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_response"));
        (await Rig.Serving("{\"issues\":[],\"isLast\":true}").UsingAsync(other =>
            other.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)))
            .ShouldBeOfType<ImportPageResult.Page>().Issues.ShouldBeEmpty();
    }

    [Fact]
    public async Task FetchPage_BodyOverTheByteCap_IsRefusedUnparsed()
    {
        using var rig = Rig.Serving(new string(' ', JiraImportSource.MaxPageBytes + 1));

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_response"));
    }

    [Theory]
    [InlineData(7, 7)]
    [InlineData(0, 1)]
    [InlineData(3600, 3600)]
    [InlineData(null, 5)]
    public async Task FetchPage_429_ReturnsThrottledWithClampedRetryAfter(int? seconds, int expected)
    {
        using var rig = new Rig(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = seconds is null ? null : new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds.Value));
            return response;
        });

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Throttled(TimeSpan.FromSeconds(expected)));
    }

    [Fact]
    public async Task FetchPage_429WithADate_WaitsUntilThatDateOnTheInjectedClock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero));
        using var rig = new Rig(
            _ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new RetryConditionHeaderValue(clock.GetUtcNow().AddSeconds(30));
                return response;
            },
            clock);

        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Throttled(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task FetchPage_TransportErrorQuotingTheToken_LeavesTheTokenOutOfTheResult()
    {
        using var rig = new Rig(_ => throw new HttpRequestException($"connection reset while sending {Token}"));

        var result = await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed("unavailable"));
        result.ToString().ShouldNotContain(Token);
        (await rig.Source.ListResourcesAsync(Token, TestContext.Current.CancellationToken)).ShouldBeNull();
    }

    [Theory]
    [InlineData("bad token")]
    [InlineData("bad\r\ntoken")]
    [InlineData("")]
    public async Task FetchPage_TokenThatCannotBeAHeaderValue_IsUnauthorizedWithoutAnyRequest(string token)
    {
        using var rig = Rig.Serving(Fixture("custom-field.json"));

        var result = await rig.Source.FetchPageAsync(token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed("unauthorized"));
        rig.Handler.Uris.ShouldBeEmpty();
        (await rig.Source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).ShouldBeOfType<ImportPageResult.Page>();
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public async Task RegisteredClient_DisablesRedirectsAndCookies_AndRefusesRedirectStatus(HttpStatusCode status, bool succeeds)
    {
        using var inner = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(Fixture("accessible-resources.json")) };
            response.Headers.Location = new Uri("https://evil.test/collect");
            return response;
        });
        var services = new ServiceCollection();
        services.AddJiraImportClient();
        var inspected = false;
        services.Configure<HttpClientFactoryOptions>(nameof(JiraImportSource), options =>
            options.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                using var transport = builder.PrimaryHandler.ShouldBeOfType<SocketsHttpHandler>();
                transport.AllowAutoRedirect.ShouldBeFalse();
                transport.UseCookies.ShouldBeFalse();
                builder.AdditionalHandlers.ShouldContain(item => item is TrackerOutboundAllowlistHandler);
                inspected = true;
                builder.PrimaryHandler = inner;
            }));
        using var provider = services.BuildServiceProvider();
        var sut = provider.GetRequiredService<JiraImportSource>();

        var resources = await sut.ListResourcesAsync(Token, TestContext.Current.CancellationToken);

        inspected.ShouldBeTrue();
        (resources is not null).ShouldBe(succeeds);
        inner.Uris.ShouldBe(new[] { new Uri("https://api.atlassian.com" + ResourcesPath) });
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(
        RepositoryPaths.RepoRoot, "tests", "Tenancy.IntegrationTests", "TrackerFixtures", "jira", name));

    private static TrackerImportFilter Filter(
        string site = Site,
        string? query = null,
        string? project = "DEMO",
        string? epic = null,
        string? acceptanceField = null) =>
        new(site, query, project, epic, null, null, acceptanceField);

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Uris { get; } = [];

        public List<HttpMethod> Methods { get; } = [];

        public List<string?> Authorizations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uris.Add(request.RequestUri ?? throw new InvalidOperationException("A request without a destination."));
            Methods.Add(request.Method);
            Authorizations.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Rig : IDisposable
    {
        private readonly HttpClient _client;

        public Rig(Func<HttpRequestMessage, HttpResponseMessage> respond, TimeProvider? clock = null)
        {
            Handler = new StubHandler(respond);
            _client = new HttpClient(Handler);
            Source = new JiraImportSource(_client, clock ?? TimeProvider.System);
        }

        public StubHandler Handler { get; }

        public JiraImportSource Source { get; }

        public static Rig Serving(string searchBody, HttpStatusCode searchStatus = HttpStatusCode.OK) => new(request =>
            request.RequestUri?.AbsolutePath == ResourcesPath
                ? Json(Fixture("accessible-resources.json"))
                : request.RequestUri?.AbsolutePath == $"/ex/jira/{Site}/rest/api/3/search/jql"
                    ? Json(searchBody, searchStatus)
                    : new HttpResponseMessage(HttpStatusCode.NotFound));

        public async Task<T> UsingAsync<T>(Func<Rig, Task<T>> body)
        {
            using (this)
            {
                return await body(this);
            }
        }

        public void Dispose() => _client.Dispose();
    }
}
