using System.Net;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A filing refusal sends nothing to the tracker: the wrong source state, a superseded result, missing permission or
/// target, changed bytes and disabled writes all stop before dispatch. Also proves read-only sync and import never
/// write to the tracker and a later import updates the same bug item.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerFilingRefusalTests : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public TrackerFilingRefusalTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    [Theory]
    [InlineData("passed")]
    [InlineData("blocked")]
    public async Task WrongResultStatus_IsRefusedWithZeroProviderRequests(string status)
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.JiraCloud);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFilteredManualResultAsync("not a failure", status);
        world.Provider.ResetRequests();

        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, preview.ErrorMessage);
        var file = await world.FileManualAsync(connection, resultId, "sha256:" + new string('a', 64));
        file.Status.ShouldBeOneOf(HttpStatusCode.UnprocessableEntity, HttpStatusCode.Conflict);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task SupersededResult_IsRefusedWithZeroProviderRequests()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var caseId = await world.World.CreateCaseAsync(world.World.Item, "Superseded case");
        var run = await world.World.CreateRunAsync(new
        {
            name = "Superseded",
            build_label = "v1",
            selection = new { case_ids = new[] { caseId } },
            environment_revision_id = world.World.EnvironmentRevision,
            release_id = world.World.ActiveRelease,
        });
        run.Status.ShouldBe(HttpStatusCode.Created, run.ErrorMessage);
        var runId = run.Id("run_id");
        var detail = await world.World.GetRunAsync(runId);
        var runCaseId = detail.Body.GetProperty("cases")[0].GetProperty("run_case_id").GetGuid();
        var first = await AppendResultAsync(world, runId, runCaseId, "failed");
        var second = await AppendResultAsync(world, runId, runCaseId, "passed");
        second.ShouldNotBe(Guid.Empty);

        var preview = await world.PreviewManualAsync(connection, first);
        preview.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, preview.ErrorMessage);
        world.Provider.ResetRequests();
        var file = await world.FileManualAsync(connection, first, "sha256:" + new string('a', 64));
        file.Status.ShouldBeOneOf(HttpStatusCode.UnprocessableEntity, HttpStatusCode.Conflict);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ChangedPreviewHash_IsRefusedWithZeroProviderRequests()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.JiraCloud);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Changed hash", "note");
        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
        world.Provider.ResetRequests();

        var file = await world.FileManualAsync(connection, resultId, "sha256:" + new string('0', 64));
        file.Status.ShouldBe(HttpStatusCode.Conflict, file.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task NoSelectionTarget_IsRefusedWithZeroProviderRequests()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        var resultId = await world.CreateFailedManualResultAsync("No target", "note");
        world.Provider.ResetRequests();

        var preview = await world.PreviewManualAsync(connection, resultId);
        preview.Status.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity);
        var file = await world.FileManualAsync(connection, resultId, "sha256:" + new string('a', 64));
        file.Status.ShouldBeOneOf(HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("jira_cloud")]
    [InlineData("linear")]
    public async Task WritesDisabled_NeedsReauth_AndMissingPermission_AreRefused(string wire)
    {
        TrackerProviders.TryParse(wire, out var provider).ShouldBeTrue();
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var readOnly = await world.ConnectAsync(provider, write: false);
        await world.SeedSelectionAsync(readOnly);
        var resultId = await world.CreateFailedManualResultAsync("Disabled write", "note");
        world.Provider.ResetRequests();

        var disabled = await world.PreviewManualAsync(readOnly, resultId);
        disabled.Status.ShouldBe(HttpStatusCode.Conflict, disabled.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();

        var connection = await world.ConnectAsync(provider, write: true);
        await world.SeedSelectionAsync(connection);
        (await world.WithdrawAsync(connection)).Status.ShouldBe(HttpStatusCode.NoContent);
        world.Provider.ResetRequests();
        var reauth = await world.PreviewManualAsync(connection, resultId);
        reauth.Status.ShouldBe(HttpStatusCode.Conflict, reauth.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();

        var viewer = await world.World.AddMemberAsync("viewer");
        world.Provider.ResetRequests();
        var forbidden = await world.PreviewManualAsync(connection, resultId, viewer);
        forbidden.Status.ShouldBe(HttpStatusCode.Forbidden, forbidden.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnotherProject_IsRefusedWithZeroProviderRequests()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Other project", "note");
        world.Provider.ResetRequests();

        var answer = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.World.ForeignProject:D}/tracker/issues/preview", world.As(),
            new { connection_id = connection, source = new { manual_result_id = resultId } });
        answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task CallerWithoutSourceReadPermission_IsRefusedWithZeroProviderRequests()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("No read right", "note");
        var member = await SeedTrackerOnlyMemberAsync(world);
        world.Provider.ResetRequests();

        var preview = await world.PreviewManualAsync(connection, resultId, member);
        preview.Status.ShouldBe(HttpStatusCode.Forbidden, preview.ErrorMessage);
        var file = await world.FileManualAsync(connection, resultId, "sha256:" + new string('a', 64), user: member);
        file.Status.ShouldBe(HttpStatusCode.Forbidden, file.ErrorMessage);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task OrdinaryConnectSyncAndImport_SendNoWriteRequest()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectAsync(TrackerProvider.Linear, write: false);
        await world.SeedSelectionAsync(connection);
        world.Provider.ResetRequests();

        var import = await world.ImportAsync(connection, "team-1");
        import.Status.ShouldBe(HttpStatusCode.OK, import.ErrorMessage);
        var sync = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/tracker-connections/{connection:D}/sync", world.As(), null, NewKey());
        sync.Status.ShouldBeOneOf(HttpStatusCode.Accepted, HttpStatusCode.OK);
        world.Provider.Requests.ShouldNotBeEmpty();
        world.Provider.Requests.ShouldAllBe(r => !world.Provider.IsWrite(r));
    }

    [Fact]
    public async Task NextImport_UpdatesTheSameBugItem_AndKeepsKindBug()
    {
        await using var world = await TrackerFilingWorld.StartAsync(_fixture, _hosts);
        var connection = await world.ConnectWriteAsync(TrackerProvider.Linear);
        await world.SeedSelectionAsync(connection);
        var resultId = await world.CreateFailedManualResultAsync("Imported bug", "note");
        var filed = await world.FileManualAsync(connection, resultId);
        filed.Status.ShouldBe(HttpStatusCode.OK, filed.ErrorMessage);
        filed.Text("state").ShouldBe("linked");
        var issue = world.Provider.Issues.Single(i => i.Key != "LINK");
        var itemId = filed.Body.GetProperty("tracker_item_id").GetGuid();

        world.Provider.Rename(issue.ProviderId, "Imported bug renamed upstream");
        var import = await world.ImportAsync(connection, "team-1");
        import.Status.ShouldBe(HttpStatusCode.OK, import.ErrorMessage);

        (await world.CountAsync("tracker_item", $"provider_id = '{issue.ProviderId}'")).ShouldBe(1);
        (await world.ScalarAsync<string>(
            $"select kind || '|' || title from public.tracker_item where org_id = '{world.Org:D}' and id = '{itemId:D}'"))
            .ShouldBe("bug|Imported bug renamed upstream");
    }

    private static async Task<Guid> AppendResultAsync(
        TrackerFilingWorld world, Guid runId, Guid runCaseId, string status)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, ManualRunWorld.RunPath(runId) + "/results", world.As(),
            new { run_case_id = runCaseId, status, note = "second result" }, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        return answer.Id("result_id");
    }

    internal static async Task<Guid> SeedTrackerOnlyMemberAsync(TrackerFilingWorld world)
    {
        var user = Guid.CreateVersion7();
        var role = Guid.CreateVersion7();
        var email = $"tracker-only-{user:N}@example.test";
        await world.ExecuteAsync($"""
            insert into public."user" (id, email) values ('{user:D}', '{email}');
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (gen_random_uuid(), '{world.Org:D}', '{user:D}', '{email}', 'active');
            insert into public.role (id, org_id, code, name, is_builtin, kind)
            values ('{role:D}', '{world.Org:D}', 'tracker_only_{role:N}', 'Tracker only', false, 'member');
            insert into public.role_permission (id, org_id, role_id, permission_code)
            values (gen_random_uuid(), '{world.Org:D}', '{role:D}', 'tracker:create_issue');
            insert into public.membership_role (id, org_id, membership_id, role_id)
            select gen_random_uuid(), '{world.Org:D}', m.id, '{role:D}'
              from public.membership m
             where m.org_id = '{world.Org:D}' and m.user_id = '{user:D}';
            """);
        return user;
    }
}
