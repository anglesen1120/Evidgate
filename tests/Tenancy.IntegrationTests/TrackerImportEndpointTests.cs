using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The import routes over the real host: the permission and ownership checks run before any provider call or token read,
/// a connection of another project, tenant or a disconnected one is a bare 404, an expired or reauthorisation-pending
/// token is a 409 with a safe category, and no token reaches a response, a log line or an audit row.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerImportEndpointTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerImportEndpointTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Import_ConnectionOfAnotherProject_Answers404BeforeAnyProviderCall()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));

        var refused = await world.ImportAsync(project: world.World.OtherProject);

        refused.Status.ShouldBe(HttpStatusCode.NotFound);
        world.Source.AllCalls.ShouldBe(0);
        (await world.CountAsync("requirement")).ShouldBe(0);

        // Control: the connection's own project reaches the source and writes there.
        var served = await world.ImportAsync();
        served.Status.ShouldBe(HttpStatusCode.OK);
        world.Source.Calls.Count.ShouldBe(1);
        (await world.CountAsync("requirement", $"project_id = '{world.World.Project:D}'")).ShouldBe(1);
        (await world.CountAsync("requirement", $"project_id = '{world.World.OtherProject:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Routes_ConnectionOfAnotherTenant_Answer404BeforeAnyProviderCall()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var stranger = Guid.CreateVersion7();
        var strangerOrg = await CreateOrgAsync(world.Client, stranger, Unique.Slug("other"));
        var strangerProject = await CreateProjectAsync(world.Client, stranger, strangerOrg, Unique.Slug("app"));
        var strangerCaller = TenancyApiFactory.Resolved(user: stranger, orgHeader: strangerOrg);

        (await world.ResourcesAsync(strangerCaller, strangerProject)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.PreviewAsync(null, strangerCaller, strangerProject)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.ImportAsync(null, strangerCaller, strangerProject)).Status.ShouldBe(HttpStatusCode.NotFound);

        world.Source.AllCalls.ShouldBe(0);
        (await world.CountAsync("tracker_item")).ShouldBe(0);

        // Control: the owner reaches the same connection.
        (await world.ResourcesAsync()).Status.ShouldBe(HttpStatusCode.OK);
        world.Source.ListCalls.ShouldBe(1);
    }

    [Fact]
    public async Task Routes_DisconnectedConnection_Answer404WithoutAProviderCall()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        (await world.ResourcesAsync()).Status.ShouldBe(HttpStatusCode.OK);
        var removed = await world.Client.SendAsync(HttpMethod.Delete, world.RoutePrefix(), world.Admin, null, NewKey());
        removed.Status.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);
        var before = world.Source.AllCalls;

        (await world.ResourcesAsync()).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.PreviewAsync()).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.NotFound);

        world.Source.AllCalls.ShouldBe(before);
    }

    [Fact]
    public async Task Routes_UnknownConnectionId_Answer404()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);

        (await world.ImportAsync(connection: Guid.NewGuid())).Status.ShouldBe(HttpStatusCode.NotFound);
        (await world.ResourcesAsync(connection: Guid.NewGuid())).Status.ShouldBe(HttpStatusCode.NotFound);

        world.Source.AllCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Routes_ReadOnlyCaller_MayListAndPreviewButNotImport()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));
        var reader = world.Service("authoring:read");

        (await world.ResourcesAsync(reader)).Status.ShouldBe(HttpStatusCode.OK);
        (await world.PreviewAsync(null, reader)).Status.ShouldBe(HttpStatusCode.OK);
        var calls = world.Source.AllCalls;
        calls.ShouldBe(2);

        var refused = await world.ImportAsync(null, reader);

        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        world.Source.AllCalls.ShouldBe(calls);
        (await world.CountAsync("requirement")).ShouldBe(0);

        // Control: a writer imports.
        (await world.ImportAsync(null, world.Service("authoring:write"))).Status.ShouldBe(HttpStatusCode.OK);
        (await world.CountAsync("requirement")).ShouldBe(1);
    }

    [Fact]
    public async Task Routes_CallerWithoutAnyAuthoringPermission_IsRefusedBeforeAnyProviderCall()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        var nobody = world.Service("project:write");

        (await world.ResourcesAsync(nobody)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.PreviewAsync(null, nobody)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await world.ImportAsync(null, nobody)).Status.ShouldBe(HttpStatusCode.Forbidden);

        world.Source.AllCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Import_ConnectionAwaitingReauthorisation_Answers409WithoutReadingTheToken()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        await world.World.Fixture.ExecuteAsync(
            world.World.Database, $"update public.tracker_connection set state = 'needs_reauth' where id = '{world.Connection:D}'");

        var refused = await world.ImportAsync();

        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("tracker_reauth_required");
        world.Source.AllCalls.ShouldBe(0);
        (await world.ResourcesAsync()).Status.ShouldBe(HttpStatusCode.Conflict);
        (await world.PreviewAsync()).Status.ShouldBe(HttpStatusCode.Conflict);
        world.Source.AllCalls.ShouldBe(0);
    }

    [Fact]
    public async Task Import_ExpiredAccessToken_Answers409AndLiveOneIsServed()
    {
        await using var expired = await TrackerImportWorld.StartAsync(_fixture, tokenExpiresAt: DateTimeOffset.UtcNow.AddHours(-1));
        await using var live = await TrackerImportWorld.StartAsync(_fixture, tokenExpiresAt: DateTimeOffset.UtcNow.AddHours(1));
        expired.Source.Pages[Start] = PageOf(null, Issue("S1"));
        live.Source.Pages[Start] = PageOf(null, Issue("S1"));

        var refused = await expired.ImportAsync();
        var served = await live.ImportAsync();

        refused.Status.ShouldBe(HttpStatusCode.Conflict);
        refused.ErrorCode.ShouldBe("tracker_reauth_required");
        expired.Source.AllCalls.ShouldBe(0);
        served.Status.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("{\"resource_id\":\"team-1\",\"surprise\":\"x\"}")]
    [InlineData("{\"query\":\"checkout\"}")]
    [InlineData("{\"resource_id\":7}")]
    [InlineData("[]")]
    public async Task Import_InvalidBody_Answers422WithoutAProviderCall(string json)
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1"));

        var refused = await world.Client.SendRawAsync(HttpMethod.Post, $"{world.RoutePrefix()}/import", world.Admin, json);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        world.Source.AllCalls.ShouldBe(0);

        // Control: the valid selection imports.
        (await world.ImportAsync()).Status.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Import_Token_NeverReachesAResponseALogLineOrAnAuditRow()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        world.Source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, null, "Pays by card."));

        var answers = new[]
        {
            await world.ResourcesAsync(),
            await world.PreviewAsync(),
            await world.ImportAsync(),
            await world.ImportAsync(new { resource_id = "team-1", cursor = "unknown" }),
        };

        // Control: the token did reach the source, and the import ran and was audited.
        world.Source.Calls.ShouldAllBe(call => call.Token == TrackerImportWorld.AccessCanary);
        world.Source.Calls.ShouldNotBeEmpty();
        var audit = await world.AuditTextAsync();
        audit.ShouldContain(row => row.Contains("tracker.import", StringComparison.Ordinal));

        foreach (var answer in answers)
        {
            answer.Body.GetRawText().ShouldNotContain(TrackerImportWorld.AccessCanary);
            answer.Body.GetRawText().ShouldNotContain("refresh-canary-import-0001");
        }

        audit.ShouldAllBe(row => !row.Contains("canary-import", StringComparison.Ordinal));
        world.Logs.Entries.SelectMany(entry => entry.Texts).ShouldAllBe(text => !text.Contains("canary-import", StringComparison.Ordinal));
    }
}
