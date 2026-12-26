using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using Authoring = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests;
using World = Tenancy.IntegrationTests.AuthoringGeneratedScriptIntegrationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The page files of a generated script over the real host, PostgreSQL and object store: upload, completion, list and
/// download by a member and by an API token.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class GeneratedScriptFileRouteTests(
    PostgresTenancyFixture fixture, TenancyHostPool hosts, SeaweedFsStore store)
    : IClassFixture<TenancyHostPool>, IClassFixture<SeaweedFsStore>
{
    private const string Outline = "a11y_snapshot";

    private const string Screenshot = "screenshot";

    private Authoring Harness => new(fixture, hosts);

    [Fact]
    public async Task Upload_ByAMember_IsListedAndDownloadableOnceCleanOnlyWithTheSensitiveRight()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var body = Page("member");
        var minted = await MintAsync(world, script, Request(body, steps: [2, 1]));
        minted.Status.ShouldBe(HttpStatusCode.OK, minted.ErrorMessage);
        var artifact = minted.Id("artifact_id");
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        (await ItemsAsync(world, script)).ShouldBeEmpty();

        var completed = await CompleteAsync(world, script, artifact);

        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        completed.Text("state").ShouldBe("ready");
        (await store.ExistsAsync(ScriptFileSeed.Key(world.Org, world.Project, script, artifact))).ShouldBeTrue();
        (await Harness.AuditCountAsync(world, "artifact.mint", artifact)).ShouldBe(1);
        (await Harness.AuditCountAsync(world, "artifact.complete", artifact)).ShouldBe(1);

        var maintainer = await MemberAsync(world, "test_maintainer");
        var viewer = await MemberAsync(world, "viewer");
        var pending = (await ItemsAsync(world, script, maintainer)).ShouldHaveSingleItem();
        pending.GetProperty("artifact_id").GetGuid().ShouldBe(artifact);
        pending.GetProperty("kind").GetString().ShouldBe(Outline);
        pending.GetProperty("step_nos").EnumerateArray().Select(step => step.GetInt32()).ShouldBe([1, 2]);
        pending.GetProperty("scan_state").GetString().ShouldBe("pending");
        pending.GetProperty("content_gated").GetBoolean().ShouldBeTrue();
        BytesOf(pending).ShouldBeNull();
        var unscanned = await DownloadAsync(world, artifact, maintainer);
        unscanned.Status.ShouldBe(HttpStatusCode.Conflict, unscanned.ErrorMessage);
        unscanned.ErrorCode.ShouldBe("artifact_state_conflict");

        await MarkCleanAsync(world, artifact);

        var clean = (await ItemsAsync(world, script, maintainer)).ShouldHaveSingleItem();
        clean.GetProperty("content_gated").GetBoolean().ShouldBeFalse();
        BytesOf(clean).ShouldBe(body.LongLength);
        var download = await DownloadAsync(world, artifact, maintainer);
        download.Status.ShouldBe(HttpStatusCode.OK, download.ErrorMessage);

        var gated = (await ItemsAsync(world, script, viewer)).ShouldHaveSingleItem();
        gated.GetProperty("content_gated").GetBoolean().ShouldBeTrue();
        BytesOf(gated).ShouldBeNull();
        var refused = await DownloadAsync(world, artifact, viewer);
        refused.Status.ShouldBe(HttpStatusCode.Forbidden, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("sensitivity_forbidden");
    }

    [Fact]
    public async Task Upload_ByAnApiToken_CompletesAndListsTheFileGated()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        var token = await TokenAsync(world, "script:generate", "authoring:read");

        var artifact = await UploadAsync(world, script, Page("token"), caller: token);

        await MarkCleanAsync(world, artifact);
        var item = (await ItemsAsync(world, script, token)).ShouldHaveSingleItem();
        item.GetProperty("artifact_id").GetGuid().ShouldBe(artifact);
        item.GetProperty("state").GetString().ShouldBe("ready");
        item.GetProperty("content_gated").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task List_ScriptOfAnotherProject_AnswersNotFound()
    {
        await using var world = await StartAsync();
        var script = await ScriptAsync(world);
        await UploadAsync(world, script, Page("listed"));
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("files-sibling"));
        (await ItemsAsync(world, script)).Count.ShouldBe(1);

        var refused = await world.Client.SendAsync(HttpMethod.Get, Files(world, script, sibling), world.As);

        refused.Status.ShouldBe(HttpStatusCode.NotFound, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("not_found");
    }

    private async Task<World> StartAsync(Action<IServiceCollection>? services = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.Ci(fixture.AppConnectionString(database), store.Configuration(), services);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("files"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("files"));
        return new World(api, client, database, user, org, project);
    }

    private async Task<Guid> ScriptAsync(World world) =>
        (await Harness.SeedStabilityScriptAsync(world, Unique.Slug("files"))).ScriptId;

    private async Task<Action<HttpRequestHeaders>> MemberAsync(World world, string role) =>
        TenancyApiFactory.Resolved(
            user: await AddMemberAsync(fixture, world.Database, world.Org, role), orgHeader: world.Org);

    private static async Task<Action<HttpRequestHeaders>> TokenAsync(World world, params string[] permissions)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            world.As,
            new { name = Unique.Slug("files"), permissions, expires_at = DateTimeOffset.UtcNow.AddDays(7) },
            NewKey());
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return Bearer(answer.Text("token")!);
    }

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.TryAddWithoutValidation("Authorization", "Bearer " + token);

    private static byte[] Page(string name) => Encoding.UTF8.GetBytes($$"""{"role":"main","name":"{{name}}"}""");

    private static Dictionary<string, object> Request(
        byte[] body, string kind = Outline, string? mediaType = null, int[]? steps = null) => new()
        {
            ["kind"] = kind,
            ["media_type"] = mediaType ?? (kind == Screenshot ? ScriptFileSeed.PngType : ScriptFileSeed.JsonType),
            ["bytes"] = body.LongLength,
            ["sha256"] = AuthoringInputUploadWorld.Sha(body),
            ["step_nos"] = steps ?? [1],
        };

    private static string Files(World world, Guid script, Guid? project = null) =>
        $"/v1/projects/{project ?? world.Project:D}/generated-scripts/{script:D}/artifacts";

    private static Task<ApiAnswer> MintAsync(
        World world, Guid script, object body, Action<HttpRequestHeaders>? caller = null, Guid? project = null) =>
        world.Client.SendAsync(
            HttpMethod.Post, Files(world, script, project) + "/upload-url", caller ?? world.As, body, NewKey());

    private static Task<ApiAnswer> CompleteAsync(
        World world, Guid script, Guid artifact, Action<HttpRequestHeaders>? caller = null) =>
        world.Client.SendAsync(
            HttpMethod.Post, $"{Files(world, script)}/{artifact:D}/complete", caller ?? world.As, null, NewKey());

    /// <summary>Mints and puts one file, leaving it for its completion.</summary>
    private static async Task<Guid> PendingAsync(
        World world, Guid script, byte[] body, Action<HttpRequestHeaders>? caller = null)
    {
        var minted = await MintAsync(world, script, Request(body), caller);
        minted.Status.ShouldBe(HttpStatusCode.OK, minted.ErrorMessage);
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue();
        return minted.Id("artifact_id");
    }

    private static async Task<Guid> UploadAsync(
        World world, Guid script, byte[] body, Action<HttpRequestHeaders>? caller = null)
    {
        var artifact = await PendingAsync(world, script, body, caller);
        var completed = await CompleteAsync(world, script, artifact, caller);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        completed.Text("state").ShouldBe("ready");
        return artifact;
    }

    private static async Task<IReadOnlyList<JsonElement>> ItemsAsync(
        World world, Guid script, Action<HttpRequestHeaders>? caller = null)
    {
        var answer = await world.Client.SendAsync(HttpMethod.Get, Files(world, script), caller ?? world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return [.. answer.Body.GetProperty("items").EnumerateArray()];
    }

    private static long? BytesOf(JsonElement item) =>
        item.TryGetProperty("bytes", out var bytes) && bytes.ValueKind == JsonValueKind.Number ? bytes.GetInt64() : null;

    private static Task<ApiAnswer> DownloadAsync(World world, Guid artifact, Action<HttpRequestHeaders> caller) =>
        world.Client.SendAsync(HttpMethod.Get, $"/v1/artifacts/{artifact:D}/download-url", caller);

    /// <summary>The scan runs in the Worker, which this host does not compose.</summary>
    private Task MarkCleanAsync(World world, Guid artifact) =>
        fixture.ExecuteAsync(
            world.Database, $"update public.artifact set scan_state = 'clean' where id = '{artifact:D}'");

    private Task<long> RowsAsync(World world) =>
        Harness.CountAsync(world, "artifact", $"org_id = '{world.Org:D}'");

    private Task<string> StateAsync(World world, Guid artifact) =>
        fixture.ScalarAsync<string>(world.Database, $"select state from public.artifact where id = '{artifact:D}'");

    private static string? Reason(ApiAnswer answer) =>
        answer.Body.GetProperty("error").GetProperty("details")[0].GetProperty("reason").GetString();
}
