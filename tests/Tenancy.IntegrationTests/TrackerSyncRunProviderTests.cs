using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.LinearTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A sync run over the real Linear provider source, its fake HTTP host and the real writer: every request is a read
/// GraphQL query on the API host, the hostile redirect answer is not followed, and planted secrets never reach the
/// logs, the audit rows or the sync row.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncRunProviderTests
{
    private const string TokenCanary = "sync-token-canary-xyz-9";
    private const string BodyCanary = "As a tester I sign in.";
    private const string FilterCanary = "jql-filter-canary-zzz";

    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncRunProviderTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task LinearSync_ReadsOnlyQueriesOnTheApiHost_IgnoresTheHostileRedirect_AndRedactsSecrets()
    {
        var host = Host(request => Json(request.Variables.GetProperty("after").ValueKind == System.Text.Json.JsonValueKind.String
            ? Fixture("issues-mixed.json")
            : Fixture("issues-page-more.json")));
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear, Token = TokenCanary };
        var source = Source(host);
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(new TrackerImportFilter(
            "team-1", Query: null, ProjectRef: null, EpicRef: null, CycleRef: null, BugLabel: FilterCanary, AcceptanceField: null));
        var initialLogCount = world.Logs.Entries.Count;

        await world.SyncAsync();

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        host.Requests.ShouldNotBeEmpty();
        host.Requests.Any(request => request.Uri!.Host == "evil.test").ShouldBeFalse();
        host.Requests.ShouldAllBe(request =>
            request.Uri!.Host == "api.linear.app"
            && request.Uri.AbsolutePath == "/graphql"
            && request.Method == HttpMethod.Post
            && request.Authorization == $"Bearer {TokenCanary}"
            && request.Query.TrimStart().StartsWith("query", StringComparison.Ordinal)
            && !request.Query.Contains("mutation", StringComparison.OrdinalIgnoreCase));
        host.IssueRequests.Count().ShouldBeGreaterThanOrEqualTo(2);

        var audit = await world.AuditTextAsync();
        audit.ShouldContain(row => row.Contains("tracker.sync.finish", StringComparison.Ordinal));
        audit.ShouldContain(row => row.Contains("tracker.sync.page", StringComparison.Ordinal));
        audit.ShouldAllBe(row => !row.Contains(TokenCanary, StringComparison.Ordinal));
        audit.ShouldAllBe(row => !row.Contains(BodyCanary, StringComparison.Ordinal));
        audit.ShouldAllBe(row => !row.Contains(FilterCanary, StringComparison.Ordinal));

        var syncLogs = world.Logs.Entries.Skip(initialLogCount).SelectMany(entry => entry.Texts).ToList();
        syncLogs.ShouldNotBeEmpty();
        syncLogs.ShouldAllBe(text => !text.Contains(TokenCanary, StringComparison.Ordinal));
        syncLogs.ShouldAllBe(text => !text.Contains(BodyCanary, StringComparison.Ordinal));
        syncLogs.ShouldAllBe(text => !text.Contains(FilterCanary, StringComparison.Ordinal));

        var row = await world.SyncRowTextAsync();
        row.ShouldContain("completed");
        row.ShouldNotContain(TokenCanary, Case.Insensitive);
        row.ShouldNotContain(BodyCanary, Case.Insensitive);
        row.ShouldNotContain(FilterCanary, Case.Insensitive);
    }

    [Fact]
    public async Task LinearSync_RealRedirectToAnotherHost_IsNeverFollowedByTheRegisteredClient()
    {
        // The stub answers a real 302 whose Location names another host; the catch-all transport mirrors the configured
        // SocketsHttpHandler.AllowAutoRedirect, so following the redirect would show the other host as requested.
        var host = Host(_ =>
        {
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("https://evil.test/collect");
            return redirect;
        });
        HttpMessageHandler? transport = null;
        var services = new ServiceCollection();
        services.AddLinearImportClient();
        services.Configure<HttpClientFactoryOptions>(nameof(LinearImportSource), options =>
            options.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                var configured = builder.PrimaryHandler.ShouldBeOfType<SocketsHttpHandler>();
                transport = new RedirectProbe(host, configured.AllowAutoRedirect);
                builder.PrimaryHandler = transport;
            }));
        await using var provider = services.BuildServiceProvider();
        var source = provider.GetRequiredService<LinearImportSource>();
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear, Token = TokenCanary };
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(new TrackerImportFilter("team-1", null, null, null, null, null, null));

        await world.SyncAsync();

        var probe = transport.ShouldBeOfType<RedirectProbe>();
        probe.Requested.ShouldNotBeEmpty();
        probe.Requested.ShouldAllBe(uri => uri.Host == "api.linear.app");
        host.Requests.ShouldAllBe(request => request.Uri!.Host == "api.linear.app");
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("unavailable");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task LinearSync_ForbiddenAnswer_FailsTheRunWithForbiddenAndKeepsTheConnectionActive()
    {
        var host = Host(_ => Json("{\"errors\":[]}", HttpStatusCode.Forbidden));
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear, Token = TokenCanary };
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, Source(host), tokens);
        await world.SelectAsync(new TrackerImportFilter("team-1", null, null, null, null, null, null));

        await world.SyncAsync();

        host.IssueRequests.Count().ShouldBeGreaterThanOrEqualTo(1);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("forbidden");
        (await world.ConnectionStateAsync()).ShouldBe("active");
        var stored = await world.Fixture.ScalarAsync<bool>(
            world.Database,
            $"""
             select state = 'active' and access_token_cipher is not null and refresh_token_cipher is not null
               from public.tracker_connection
              where org_id = '{world.Org:D}' and id = '{world.Connection:D}'
             """);
        stored.ShouldBeTrue();
        (await world.AuditTextAsync()).ShouldAllBe(row => !row.Contains("needs_reauth", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task LinearSync_ErrorAnswerEchoingSecrets_LeavesNoneInLogsAuditOrTheSyncRow(HttpStatusCode status)
    {
        var echoed = $"{TokenCanary} {BodyCanary} {FilterCanary}";
        var host = Host(_ => Json($"{{\"errors\":[{{\"message\":\"{echoed}\"}}]}}", status));
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear, Token = TokenCanary };
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, Source(host), tokens);
        await world.SelectAsync(new TrackerImportFilter(
            "team-1", Query: null, ProjectRef: null, EpicRef: null, CycleRef: null, BugLabel: FilterCanary, AcceptanceField: null));
        var initialLogCount = world.Logs.Entries.Count;

        await world.SyncAsync();

        host.Requests.ShouldNotBeEmpty();
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        string[] canaries = [TokenCanary, BodyCanary, FilterCanary];
        var audit = await world.AuditTextAsync();
        audit.ShouldContain(row => row.Contains("tracker.sync.finish", StringComparison.Ordinal));
        var syncLogs = world.Logs.Entries.Skip(initialLogCount).SelectMany(entry => entry.Texts).ToList();
        syncLogs.ShouldNotBeEmpty();
        var row = await world.SyncRowTextAsync();
        foreach (var canary in canaries)
        {
            audit.ShouldAllBe(text => !text.Contains(canary, StringComparison.Ordinal));
            syncLogs.ShouldAllBe(text => !text.Contains(canary, StringComparison.Ordinal));
            row.ShouldNotContain(canary, Case.Insensitive);
        }
    }

    /// <summary>Mirrors the configured redirect setting over the fake host and records every URI a request reached.</summary>
    private sealed class RedirectProbe(HttpMessageHandler inner, bool followRedirects) : DelegatingHandler(inner)
    {
        public List<Uri> Requested { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!);
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var location = response.Headers.Location;
            if (!followRedirects || location is null
                || (int)response.StatusCode is < 300 or >= 400)
            {
                return response;
            }

            var next = new Uri(request.RequestUri!, location);
            Requested.Add(next);
            using var followed = new HttpRequestMessage(request.Method, next);
            return await base.SendAsync(followed, cancellationToken).ConfigureAwait(false);
        }
    }
}
