using Evidgate.Modules.Authoring.Trackers.Application;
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
}
