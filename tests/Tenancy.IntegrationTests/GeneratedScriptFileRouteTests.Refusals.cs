using System.Net;
using System.Net.Http.Headers;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>Every refused upload request stores no row; each is paired with a request that is accepted.</summary>
public sealed partial class GeneratedScriptFileRouteTests
{
    private static readonly string[] CiScopes = ["artifact:write"];

    [Fact]
    public async Task Mint_InvalidRequest_IsRefusedWithoutARow()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var body = Page("invalid");

        await AssertRefusedAsync(
            world, script, Request(body, steps: [3]), HttpStatusCode.UnprocessableEntity, "request_invalid", "unknown_step");
        await AssertRefusedAsync(
            world, script, Request(body, steps: []), HttpStatusCode.UnprocessableEntity, "request_invalid");
        await AssertRefusedAsync(
            world, script, Request(body, steps: [1, 1]), HttpStatusCode.UnprocessableEntity, "request_invalid");
        await AssertRefusedAsync(
            world, script, Request(body, kind: "trace"), HttpStatusCode.UnprocessableEntity, "kind_unknown");
        await AssertRefusedAsync(
            world, script, Request(body, mediaType: "text/plain"),
            HttpStatusCode.UnprocessableEntity, "media_type_not_allowed");
        await AssertRefusedAsync(
            world, Guid.CreateVersion7(), Request(body), HttpStatusCode.NotFound, "not_found");

        var accepted = await MintAsync(world, script, Request(body, steps: [2]));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
    }

    [Fact]
    public async Task Mint_Screenshot_NeedsTheProjectsOwnEnabledPolicyRow()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var picture = AuthoringInputUploadWorld.Png();

        await AssertRefusedAsync(
            world, script, Request(picture, Screenshot), HttpStatusCode.UnprocessableEntity, "kind_disabled");
        await SetPolicyAsync(world, Screenshot, enabled: false);
        await AssertRefusedAsync(
            world, script, Request(picture, Screenshot), HttpStatusCode.UnprocessableEntity, "kind_disabled");
        await SetPolicyAsync(world, Screenshot, enabled: true);
        await AssertRefusedAsync(
            world, script, Request(picture, Screenshot, mediaType: "image/jpeg"),
            HttpStatusCode.UnprocessableEntity, "media_type_not_allowed");

        var accepted = await MintAsync(world, script, Request(picture, Screenshot));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
    }

    [Fact]
    public async Task Mint_ScriptOfAnotherProjectOrOrganization_AnswersNotFoundWithoutARow()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("files-sibling"));
        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("files-other"));
        var other = world with
        {
            User = otherUser,
            Org = otherOrg,
            Project = await CreateProjectAsync(world.Client, otherUser, otherOrg, Unique.Slug("files-other")),
        };
        var foreign = await ScriptAsync(other);
        var body = Page("foreign");

        var crossProject = await MintAsync(world, script, Request(body), project: sibling);
        crossProject.Status.ShouldBe(HttpStatusCode.NotFound, crossProject.ErrorMessage);
        crossProject.ErrorCode.ShouldBe("not_found");
        await AssertRefusedAsync(world, foreign, Request(body), HttpStatusCode.NotFound, "not_found");
        (await RowsAsync(world)).ShouldBe(0);
        (await RowsAsync(other)).ShouldBe(0);

        var own = await MintAsync(world, script, Request(body));
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        var theirs = await MintAsync(other, foreign, Request(body));
        theirs.Status.ShouldBe(HttpStatusCode.OK, theirs.ErrorMessage);
    }

    [Fact]
    public async Task Mint_RetiredScript_IsRefusedWithoutARow()
    {
        await using var world = await StartAsync();
        var retired = await ScriptAsync(world);
        var live = await ScriptAsync(world);
        await RetireAsync(world, retired);
        var body = Page("retired");

        await AssertRefusedAsync(
            world, retired, Request(body), HttpStatusCode.Conflict, "invalid_transition", "script_retired");

        var accepted = await MintAsync(world, live, Request(body));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
    }

    [Fact]
    public async Task Mint_BytesAlreadyStored_IsRefusedForTheSameScriptOnly()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var sibling = await ScriptAsync(world);
        var body = Page("duplicate");
        await UploadAsync(world, script, body);

        await AssertRefusedAsync(world, script, Request(body), HttpStatusCode.Conflict, "artifact_already_stored");

        var elsewhere = await MintAsync(world, sibling, Request(body));
        elsewhere.Status.ShouldBe(HttpStatusCode.OK, elsewhere.ErrorMessage);
        var changed = await MintAsync(world, script, Request(Page("changed")));
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);
    }

    [Fact]
    public async Task Mint_PastTheFileLimit_IsRefusedWithoutARow()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        for (var file = 0; file < 19; file++)
        {
            await fixture.ExecuteAsync(
                world.Database,
                ScriptFileSeed.FileSql(world.Org, world.Project, script, Guid.CreateVersion7(), new ScriptFileOptions()));
        }

        var twentieth = await MintAsync(world, script, Request(Page("twentieth")));
        twentieth.Status.ShouldBe(HttpStatusCode.OK, twentieth.ErrorMessage);

        await AssertRefusedAsync(
            world, script, Request(Page("over")), HttpStatusCode.Conflict, "script_file_limit");
    }

    [Fact]
    public async Task Mint_CallerWithoutTheScriptRight_IsRefusedWithoutARow()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("files-sibling"));
        var body = Request(Page("callers"));
        Action<HttpRequestHeaders>[] callers =
        [
            await MemberAsync(world, "viewer"),
            await MemberAsync(world, "qa_engineer"),
            await TokenAsync(world, "authoring:read"),
            await TokenAsync(world with { Project = sibling }, "script:generate"),
            await CiAsync(world),
        ];

        foreach (var caller in callers)
        {
            var refused = await MintAsync(world, script, body, caller);
            refused.Status.ShouldBe(HttpStatusCode.Forbidden, refused.ErrorMessage);
        }

        await using var agent = TenancyApiFactory.WithPrincipal(
            fixture.AppConnectionString(world.Database),
            world.Org,
            world.Project,
            RequestPrincipal.Agent(Guid.CreateVersion7(), Guid.CreateVersion7(), [Permissions.Script.Generate]),
            store.Configuration());
        using var client = agent.CreateClient();
        var asAgent = await client.SendAsync(
            HttpMethod.Post, Files(world, script) + "/upload-url", _ => { }, body, NewKey());
        asAgent.Status.ShouldBe(HttpStatusCode.Forbidden, asAgent.ErrorMessage);

        (await RowsAsync(world)).ShouldBe(0);
        var accepted = await MintAsync(world, script, body, await MemberAsync(world, "test_maintainer"));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);
    }

    private async Task AssertRefusedAsync(
        World world, Guid script, object body, HttpStatusCode status, string code, string? reason = null)
    {
        var before = await RowsAsync(world);

        var answer = await MintAsync(world, script, body);

        answer.Status.ShouldBe(status, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(code);
        if (reason is not null)
        {
            Reason(answer).ShouldBe(reason);
        }

        (await RowsAsync(world)).ShouldBe(before);
    }

    private Task SetPolicyAsync(World world, string kind, bool enabled) =>
        fixture.ExecuteAsync(
            world.Database,
            $"""
            delete from public.artifact_kind_policy where project_id = '{world.Project:D}' and kind = '{kind}';
            insert into public.artifact_kind_policy
              (id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{kind}', 1048576,
                    array['image/png', 'image/jpeg', 'application/json'], 'normal', {(enabled ? "true" : "false")});
            """);

    private static async Task<Action<HttpRequestHeaders>> CiAsync(World world)
    {
        var created = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/ingest-tokens",
            world.As,
            new { name = Unique.Slug("files-ci"), scopes = CiScopes });
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var exchanged = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/ci/token", _ => { }, new { ingest_token = created.Text("secret") });
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);
        return Bearer(exchanged.Text("token")!);
    }
}
