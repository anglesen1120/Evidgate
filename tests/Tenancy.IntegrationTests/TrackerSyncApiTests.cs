using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The tracker sync routes over the real host: a sync-now claims the connection's one run and queues exactly one task
/// (a second request coalesces, an expired lease is claimed again), the status read reports the stored row without any
/// token or selection text, and the missing-selection, reauthorisation, unknown/disconnected, sibling-project,
/// cross-tenant and read-only-member cases answer their documented refusals.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncApiTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncApiTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task SyncNow_QueuesOneTask_AndSecondWhileQueuedOrRunningQueuesNone()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        await SeedSyncAsync(world);

        var first = await SyncNowAsync(world);
        first.Status.ShouldBe(HttpStatusCode.Accepted);
        first.Text("state").ShouldBe("queued");
        first.Text("trigger").ShouldBe("manual");
        first.Body.GetProperty("next_sync_at").ValueKind.ShouldBe(JsonValueKind.String);
        (await OutboxCountAsync(world)).ShouldBe(1);

        var payload = await world.World.Fixture.ScalarAsync<string>(
            world.World.Database,
            $"select payload::text from public.outbox where org_id = '{world.World.Org:D}' and task_type = 'authoring_tracker_sync'");
        using (var document = JsonDocument.Parse(payload))
        {
            document.RootElement.GetProperty("org_id").GetGuid().ShouldBe(world.World.Org);
            document.RootElement.GetProperty("project_id").GetGuid().ShouldBe(world.World.Project);
            document.RootElement.GetProperty("connection_id").GetGuid().ShouldBe(world.Connection);
            document.RootElement.GetProperty("run_id").GetGuid().ShouldNotBe(Guid.Empty);
        }

        var firstRun = await RunIdAsync(world);
        var second = await SyncNowAsync(world);
        second.Status.ShouldBe(HttpStatusCode.Accepted);
        second.Text("state").ShouldBe("queued");
        (await OutboxCountAsync(world)).ShouldBe(1);

        await world.World.Fixture.ExecuteAsync(world.World.Database, $"""
            update public.tracker_sync set run_state = 'running'
             where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
            """);
        var running = await StatusAsync(world);
        running.Status.ShouldBe(HttpStatusCode.OK);
        running.Text("state").ShouldBe("running");
        running.Text("trigger").ShouldBe("manual");
        var third = await SyncNowAsync(world);
        third.Status.ShouldBe(HttpStatusCode.Accepted);
        third.Text("state").ShouldBe("running");
        (await OutboxCountAsync(world)).ShouldBe(1);

        await world.World.Fixture.ExecuteAsync(world.World.Database, $"""
            update public.tracker_sync set lease_until = now() - interval '1 minute'
             where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'
            """);
        var expired = await StatusAsync(world);
        expired.Status.ShouldBe(HttpStatusCode.OK);
        expired.Text("state").ShouldBe("idle");
        expired.Body.GetProperty("trigger").ValueKind.ShouldBe(JsonValueKind.Null);

        var again = await SyncNowAsync(world);
        again.Status.ShouldBe(HttpStatusCode.Accepted);
        again.Text("state").ShouldBe("queued");
        (await OutboxCountAsync(world)).ShouldBe(2);
        (await RunIdAsync(world)).ShouldNotBe(firstRun);
    }

    [Fact]
    public async Task SyncNow_RefusesMissingSelectionNeedsReauthAndUnknownConnection()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);

        var noSelection = await SyncNowAsync(world);
        noSelection.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        noSelection.ErrorCode.ShouldBe("request_invalid");
        noSelection.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString()
            .ShouldBe("selection_required");
        (await OutboxCountAsync(world)).ShouldBe(0);

        var never = await StatusAsync(world);
        never.Status.ShouldBe(HttpStatusCode.OK);
        never.Text("state").ShouldBe("idle");
        never.Body.GetProperty("trigger").ValueKind.ShouldBe(JsonValueKind.Null);
        never.Body.GetProperty("next_sync_at").ValueKind.ShouldBe(JsonValueKind.Null);
        never.Body.GetProperty("last_finished_at").ValueKind.ShouldBe(JsonValueKind.Null);
        never.Body.GetProperty("last_completed_at").ValueKind.ShouldBe(JsonValueKind.Null);
        never.Body.GetProperty("last_outcome").ValueKind.ShouldBe(JsonValueKind.Null);
        never.Body.GetProperty("last_reason").ValueKind.ShouldBe(JsonValueKind.Null);
        never.Body.GetProperty("last_counts").GetProperty("read").GetInt32().ShouldBe(0);
        never.Body.GetProperty("last_counts").GetProperty("removed").GetInt32().ShouldBe(0);

        await SeedSyncAsync(world);
        await world.World.Fixture.ExecuteAsync(world.World.Database,
            $"update public.tracker_connection set state = 'needs_reauth' where id = '{world.Connection:D}'");
        var reauth = await SyncNowAsync(world);
        reauth.Status.ShouldBe(HttpStatusCode.Conflict);
        reauth.ErrorCode.ShouldBe("tracker_reauth_required");
        (await OutboxCountAsync(world)).ShouldBe(0);

        var strangerId = Guid.CreateVersion7();
        (await SyncNowAsync(world, connection: strangerId)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await SyncNowAsync(world, project: world.World.OtherProject)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(world, connection: strangerId)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(world, project: world.World.OtherProject)).Status.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SyncRoutes_DisconnectedConnection_Answers404()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        await SeedSyncAsync(world);
        var removed = await world.Client.SendAsync(HttpMethod.Delete, world.RoutePrefix(), world.Admin, null, NewKey());
        removed.Status.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.NoContent);

        (await SyncNowAsync(world)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(world)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await OutboxCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task SyncRoutes_RefuseCrossTenantSiblingProjectAndReadOnlyMember()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        await SeedSyncAsync(world);

        var stranger = Guid.CreateVersion7();
        var strangerOrg = await CreateOrgAsync(world.Client, stranger, Unique.Slug("stranger"));
        var strangerProject = await CreateProjectAsync(world.Client, stranger, strangerOrg, Unique.Slug("strangerapp"));
        var strangerCaller = TenancyApiFactory.Resolved(user: stranger, orgHeader: strangerOrg);
        (await SyncNowAsync(world, strangerCaller, strangerProject, world.Connection)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(world, strangerCaller, strangerProject, world.Connection)).Status.ShouldBe(HttpStatusCode.NotFound);

        (await SyncNowAsync(world, project: world.World.OtherProject)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await StatusAsync(world, project: world.World.OtherProject)).Status.ShouldBe(HttpStatusCode.NotFound);
        (await OutboxCountAsync(world)).ShouldBe(0);

        var viewer = await AddMemberAsync(_fixture, world.World.Database, world.World.Org, "viewer");
        var viewerCaller = TenancyApiFactory.Resolved(user: viewer, orgHeader: world.World.Org);
        (await SyncNowAsync(world, viewerCaller)).Status.ShouldBe(HttpStatusCode.Forbidden);
        (await OutboxCountAsync(world)).ShouldBe(0);
        (await StatusAsync(world, viewerCaller)).Status.ShouldBe(HttpStatusCode.OK);

        var owner = await SyncNowAsync(world);
        owner.Status.ShouldBe(HttpStatusCode.Accepted);
        (await OutboxCountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task SyncRoutes_AnswerWithoutTokenStateVerifierSelectionOrIssueText()
    {
        await using var world = await TrackerImportWorld.StartAsync(_fixture);
        await SeedSyncAsync(world, canarySelection: true);

        var post = await SyncNowAsync(world);
        post.Status.ShouldBe(HttpStatusCode.Accepted);
        var get = await StatusAsync(world);
        get.Status.ShouldBe(HttpStatusCode.OK);

        string[] forbidden = ["canary", "selection", "verifier", "pkce", "cipher", "token", "filter", "issue"];
        string[] expectedMembers = ["state", "trigger", "next_sync_at", "last_finished_at", "last_completed_at", "last_outcome", "last_reason", "last_counts"];
        foreach (var answer in new[] { post, get })
        {
            var raw = answer.Body.GetRawText();
            foreach (var text in forbidden)
            {
                raw.Contains(text, StringComparison.OrdinalIgnoreCase).ShouldBeFalse($"a sync response must not carry '{text}': {raw}");
            }

            answer.Body.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
                .ShouldBe(expectedMembers.Order(StringComparer.Ordinal));
        }

        post.Body.GetRawText().ShouldNotContain(TrackerImportWorld.AccessCanary);
    }

    private static async Task<long> OutboxCountAsync(TrackerImportWorld world, Guid? connection = null) =>
        await world.World.Fixture.ScalarAsync<long>(
            world.World.Database,
            $"select count(*) from public.outbox where org_id = '{world.World.Org:D}' and task_type = 'authoring_tracker_sync'"
            + $" and payload->>'connection_id' = '{(connection ?? world.Connection):D}'");

    private static Task<Guid> RunIdAsync(TrackerImportWorld world) =>
        world.World.Fixture.ScalarAsync<Guid>(
            world.World.Database,
            $"select run_id from public.tracker_sync where org_id = '{world.World.Org:D}' and connection_id = '{world.Connection:D}'");

    private static Task SeedSyncAsync(TrackerImportWorld world, bool canarySelection = false)
    {
        var selection = canarySelection
            ? """{"resource_id":"selection-canary-site","query":"canary-filter-text"}"""
            : """{"resource_id":"team-1"}""";
        return world.World.Fixture.ExecuteAsync(world.World.Database, $"""
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values ('{world.World.Org:D}', '{world.World.Project:D}', '{world.Connection:D}', '{selection}'::jsonb,
                    'sha256:' || repeat('a', 64), now())
            """);
    }

    private static Task<ApiAnswer> SyncNowAsync(
        TrackerImportWorld world, Action<HttpRequestHeaders>? caller = null, Guid? project = null, Guid? connection = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            Route(world, project, connection),
            caller ?? world.Admin,
            idempotencyKey: NewKey());

    private static Task<ApiAnswer> StatusAsync(
        TrackerImportWorld world, Action<HttpRequestHeaders>? caller = null, Guid? project = null, Guid? connection = null) =>
        world.Client.SendAsync(HttpMethod.Get, Route(world, project, connection), caller ?? world.Admin);

    private static string Route(TrackerImportWorld world, Guid? project, Guid? connection) =>
        $"/v1/projects/{project ?? world.World.Project}/tracker-connections/{connection ?? world.Connection}/sync";
}
