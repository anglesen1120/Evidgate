using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.LinearTestSupport;

namespace Tenancy.IntegrationTests;

public sealed class TrackerLinearImportFailureTests
{
    [Fact]
    public async Task FetchPage_UnofferedTeam_IsRefusedBeforeAnyIssueRequest()
    {
        var host = Host(Fixture("issues-mixed.json"));
        var source = Source(host);

        var refused = await source.FetchPageAsync(Token, Filter(team: "team-other"), null, TestContext.Current.CancellationToken);
        host.IssueRequests.ShouldBeEmpty();
        var offered = await source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        refused.ShouldBe(new ImportPageResult.Failed("resource_not_offered"));
        offered.AsPage().Issues.Count.ShouldBe(5);
        host.IssueRequests.Count().ShouldBe(1);
    }

    [Fact]
    public async Task ListResources_ReturnsOfferedTeams_AndNullOnRefusal()
    {
        var offered = await Source(Host(Fixture("issues-mixed.json"))).ListResourcesAsync(Token, TestContext.Current.CancellationToken);
        var refused = await Source(new LinearStubHandler(_ => Json("{}", HttpStatusCode.Unauthorized)))
            .ListResourcesAsync(Token, TestContext.Current.CancellationToken);

        offered.ShouldNotBeNull().ShouldBe([new TrackerResource("team-1", "Platform")]);
        refused.ShouldBeNull();
    }

    [Fact]
    public async Task FetchPage_GraphQlErrorsArray_FailsTheWholePageEvenWithData()
    {
        var failed = await Source(Host(Fixture("graphql-errors.json"))).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);
        var control = await Source(Host(Fixture("issues-mixed.json"))).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        failed.ShouldBe(new ImportPageResult.Failed("invalid_response"));
        control.ShouldBeOfType<ImportPageResult.Page>();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "unauthorized")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.InternalServerError, "unavailable")]
    [InlineData(HttpStatusCode.BadRequest, "unavailable")]
    public async Task FetchPage_ProviderStatus_MapsToASafeCategory(HttpStatusCode status, string category)
    {
        var host = Host(_ => Json("{\"detail\":\"secret-provider-text\"}", status));

        var result = await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed(category));
    }

    [Theory]
    [InlineData("FORBIDDEN", "forbidden")]
    [InlineData("AUTHENTICATION_ERROR", "unauthorized")]
    public async Task FetchPage_GraphQlAuthError_MapsToItsOwnCategory(string code, string category)
    {
        var host = Host(_ => Json($"{{\"errors\":[{{\"message\":\"refused\",\"extensions\":{{\"code\":\"{code}\"}}}}]}}"));

        var result = await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed(category));
        host.IssueRequests.Count().ShouldBe(1);
    }

    [Theory]
    [InlineData("120", 120)]
    [InlineData("0", 1)]
    [InlineData("7", 7)]
    public async Task FetchPage_429_ReturnsClampedRetryAfter(string header, int expectedSeconds)
    {
        var host = Host(_ =>
        {
            var response = Json("{}", HttpStatusCode.TooManyRequests);
            response.Headers.TryAddWithoutValidation("Retry-After", header);
            return response;
        });

        var result = await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Throttled(TimeSpan.FromSeconds(expectedSeconds)));
    }

    [Fact]
    public async Task FetchPage_RateLimitedGraphQlError_IsThrottledNotFailed()
    {
        var host = Host(_ => Json(Fixture("graphql-ratelimited.json"), HttpStatusCode.BadRequest));

        var result = await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBeOfType<ImportPageResult.Throttled>().RetryAfter.ShouldBe(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("{\"data\":{\"issues\":{\"nodes\":[{\"identifier\":\"X-1\",\"title\":\"t\"}],\"pageInfo\":{\"hasNextPage\":false}}}}")]
    [InlineData("{\"data\":{\"issues\":{\"nodes\":[],\"pageInfo\":{\"hasNextPage\":true}}}}")]
    [InlineData("{\"data\":{\"issues\":{\"nodes\":{}}}}")]
    [InlineData("[]")]
    public async Task FetchPage_MalformedAnswer_IsInvalidResponse(string body)
    {
        var result = await Source(Host(body)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed("invalid_response"));
    }

    [Fact]
    public async Task FetchPage_BodyOverTheByteCap_IsRefusedUnparsed()
    {
        var oversized = new string(' ', LinearImportSource.MaxResponseBytes + 1);

        var result = await Source(Host(oversized)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        result.ShouldBe(new ImportPageResult.Failed("invalid_response"));
    }

    [Fact]
    public async Task FetchPage_TransportError_NeverCarriesTheTokenOut()
    {
        var host = Host(request => throw new HttpRequestException($"connect failed, sent {request.Authorization}"));

        var result = await Source(host).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        var failed = result.ShouldBeOfType<ImportPageResult.Failed>();
        failed.Category.ShouldBe("unavailable");
        result.ToString().ShouldNotContain(Token);
        host.Requests.Count.ShouldBe(2);
        host.Requests.ShouldAllBe(request => request.Authorization == $"Bearer {Token}" && !request.Body.Contains(Token));
    }

    [Fact]
    public async Task FetchPage_StalledBody_EndsAtTheDeadlineWithoutCancellingTheCaller()
    {
        using var stream = new StallingStream();
        var clock = new FakeTimeProvider();
        var host = Host(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        var source = Source(host, clock);

        var fetch = source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);
        await stream.ReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        fetch.IsCompleted.ShouldBeFalse();
        clock.Advance(TrackerImportHttp.PageDeadline + TimeSpan.FromSeconds(1));

        (await fetch).ShouldBe(new ImportPageResult.Failed("unavailable"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("project = private")]
    public async Task FetchPage_NonNullQuery_IsRejectedBeforeAnyRequest(string query)
    {
        var host = Host(Fixture("issues-mixed.json"));
        var source = Source(host);

        (await source.FetchPageAsync(Token, Filter() with { Query = query }, null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_filter"));
        host.Requests.ShouldBeEmpty();
        (await source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage().Issues.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task FetchPage_LoneSurrogateTitle_SkipsOnlyThatIssue()
    {
        const string body = """
            {"data":{"issues":{"nodes":[
              {"id":"bad","identifier":"PLAT-1","title":"\uD800"},
              {"id":"good","identifier":"PLAT-2","title":"valid"}
            ],"pageInfo":{"hasNextPage":false}}}}
            """;

        var page = (await Source(Host(body)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        page.Issues.Select(issue => issue.ProviderId).ShouldBe(["good"]);
        page.Issues.Single().Title.ShouldBe("valid");
        page.Skipped.ShouldBe(1);
    }

    [Fact]
    public async Task FetchPage_MarkdownScanTimesOut_SkipsOnlyThatIssue()
    {
        const string body = """
            {"data":{"issues":{"nodes":[
              {"id":"bad","identifier":"PLAT-1","title":"t"},
              {"id":"good","identifier":"PLAT-2","title":"valid"}
            ],"pageInfo":{"hasNextPage":false}}}}
            """;
        var host = Host(body);
        var source = new LinearImportSource(new HttpClient(host, disposeHandler: false), new FakeTimeProvider())
        {
            Mapper = (JsonElement node, string? bugLabel, out ImportedIssue? issue) =>
            {
                if (node.GetProperty("id").GetString() == "bad")
                {
                    throw new RegexMatchTimeoutException();
                }

                return LinearIssueMapper.TryMap(node, bugLabel, out issue);
            },
        };

        var page = (await source.FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        page.Issues.Select(issue => issue.ProviderId).ShouldBe(["good"]);
        page.Skipped.ShouldBe(1);
    }

    [Fact]
    public async Task FetchPage_BodyOverTwoMiB_IsReadWithinTheEightMiBPageCap()
    {
        var large = new string('a', 2_500_000);
        var body = JsonSerializer.Serialize(new
        {
            data = new
            {
                issues = new
                {
                    nodes = new[]
                    {
                        new { id = "big", identifier = "PLAT-1", title = "Large page", description = large },
                    },
                    pageInfo = new { hasNextPage = false },
                },
            },
        });

        var page = (await Source(Host(body)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken)).AsPage();

        page.Issues.ShouldHaveSingleItem().Body.Length.ShouldBe(20_000);
    }

    [Fact]
    public async Task FetchPage_LoneSurrogateCursor_IsInvalidResponse()
    {
        const string body = """{"data":{"issues":{"nodes":[],"pageInfo":{"hasNextPage":true,"endCursor":"\uD800"}}}}""";

        (await Source(Host(body)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_response"));
    }

    [Theory]
    [InlineData(2_048, true)]
    [InlineData(2_049, false)]
    public async Task FetchPage_CursorLength_AgreesWithTheContinuationBoundary(int length, bool accepted)
    {
        var cursor = new string('x', length);
        var body = "{\"data\":{\"issues\":{\"nodes\":[],\"pageInfo\":{\"hasNextPage\":true,\"endCursor\":\"" + cursor + "\"}}}}";

        var result = await Source(Host(body)).FetchPageAsync(Token, Filter(), null, TestContext.Current.CancellationToken);

        if (accepted)
        {
            result.AsPage().NextCursor.ShouldBe(new string('x', length));
        }
        else
        {
            result.ShouldBe(new ImportPageResult.Failed("invalid_response"));
        }
    }

    [Fact]
    public async Task FetchPage_CursorOverTheBound_IsRejectedBeforeAnyRequest()
    {
        var host = Host(Fixture("issues-mixed.json"));
        var source = Source(host);

        (await source.FetchPageAsync(Token, Filter(), new string('x', 2_049), TestContext.Current.CancellationToken))
            .ShouldBe(new ImportPageResult.Failed("invalid_cursor"));
        host.Requests.ShouldBeEmpty();
    }

    private sealed class StallingStream : MemoryStream
    {
        public override bool CanSeek => false;

        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }
}
