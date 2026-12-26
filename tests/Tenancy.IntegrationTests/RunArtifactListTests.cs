// Request URLs are written inline so each test reads as the request it sends.
#pragma warning disable CA1861
using System.Globalization;
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// <c>GET /v1/runs/{r}/artifacts</c>: the run's stored files newest first in every state, each with the page it can
/// open in and why it offers no action, and nothing that locates or fingerprints its bytes.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class RunArtifactListTests : IClassFixture<TenancyHostPool>
{
    private const string KeyA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string KeyB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly Dictionary<string, string?> BothViewers = new(StringComparer.Ordinal)
    {
        ["EVIDGATE:Viewer:ContentOrigin"] = "https://reports.viewer-content.test",
        ["EVIDGATE:Viewer:TraceOrigin"] = "https://traces.viewer-trace.test",
        ["EVIDGATE:Viewer:AppOrigin"] = "https://app.evidgate.test",
        ["EVIDGATE:VIEWER:KEY"] = Convert.ToBase64String(new byte[32]),
    };

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RunArtifactListTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org, Guid Project, Guid Run)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    /// <summary>One artifact row to seed; a later <see cref="Minute"/> is a newer file.</summary>
    private sealed record FileSeed(
        string Kind,
        string MediaType,
        string State = "ready",
        string Scan = "clean",
        string Sensitivity = "normal",
        string ExecutionKey = KeyA,
        int AttemptNo = 1,
        int Minute = 0);

    private static FileSeed Trace(int minute = 0) => new("trace", "application/zip", Minute: minute);

    private static FileSeed Report(int minute = 0) => new("raw_report", "text/html", Minute: minute);

    [Fact]
    public async Task List_EveryState_IsNewestFirstWithItsViewAndReason()
    {
        await using var world = await StartAsync(BothViewers);
        var trace = await SeedAsync(world, Trace(minute: 8));
        var report = await SeedAsync(world, Report(minute: 7));
        var sensitive = await SeedAsync(world, Trace(minute: 6) with { Sensitivity = "sensitive" });
        var flagged = await SeedAsync(world, Trace(minute: 5) with { Scan = "flagged" });
        var deleted = await SeedAsync(world, Trace(minute: 4) with { State = "deleted" });
        var pendingDelete = await SeedAsync(world, Report(minute: 3) with { State = "pending_delete" });
        var rejected = await SeedAsync(world, Report(minute: 2) with { State = "rejected" });
        var pending = await SeedAsync(world, Trace(minute: 1) with { State = "pending_upload", Scan = "pending" });
        var uploaded = await SeedAsync(world, Report() with { State = "uploaded", Scan = "pending" });
        var viewer = await AddMemberAsync(_fixture, world.Database, world.Org, "viewer");

        var answer = await ListAsync(world, world.Run, user: viewer);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Select(Describe).ShouldBe(
        [
            (trace, "ready", "trace", null, "normal", false, 10L),
            (report, "ready", "report", null, "normal", false, 10L),
            (sensitive, "ready", "trace", null, "sensitive", true, null),
            (flagged, "ready", null, "flagged", "sensitive", true, null),
            (deleted, "deleted", null, "deleted", "normal", true, null),
            (pendingDelete, "pending_delete", null, "deleted", "normal", true, null),
            (rejected, "rejected", null, "rejected", "normal", false, 10L),
            (pending, "pending_upload", null, "not_ready", "sensitive", true, null),
            (uploaded, "uploaded", null, "not_ready", "sensitive", true, null),
        ]);
        answer.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);

        var first = Items(answer)[0];
        first.GetProperty("kind").GetString().ShouldBe("trace");
        first.GetProperty("media_type").GetString().ShouldBe("application/zip");
        first.GetProperty("execution_key").GetString().ShouldBe(KeyA);
        first.GetProperty("attempt_no").GetInt32().ShouldBe(1);
        first.GetProperty("created_at").GetDateTimeOffset().ShouldBe(CreatedAt(8));

        // The founder also approves releases, so holds artifact:read_sensitive: only the deletion still gates.
        var privileged = await ListAsync(world, world.Run);
        var byId = Items(privileged).ToDictionary(item => item.GetProperty("artifact_id").GetGuid());
        byId[sensitive].GetProperty("content_gated").GetBoolean().ShouldBeFalse();
        byId[sensitive].GetProperty("bytes").GetInt64().ShouldBe(10L);
        byId[flagged].GetProperty("unavailable_reason").GetString().ShouldBe("flagged");
        byId[deleted].GetProperty("content_gated").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task List_Item_CarriesExactlyTheContractMembers()
    {
        await using var world = await StartAsync(BothViewers);
        await SeedAsync(world, Trace());

        var answer = await ListAsync(world, world.Run);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Keys(answer.Body).ShouldBe(["items", "next_cursor"]);
        Keys(Items(answer)[0]).ShouldBe(
        [
            "artifact_id", "attempt_no", "bytes", "content_gated", "created_at", "execution_key", "kind", "media_type",
            "sensitivity", "state", "unavailable_reason", "view",
        ]);
        var text = answer.Body.GetRawText();
        text.ShouldNotContain("sha256:");
        text.ShouldNotContain("org/");
        text.ShouldNotContain("://");
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "report")]
    public async Task List_WithoutTheViewerOrigin_OffersNoPageThere(bool contentOrigin, string? reportView)
    {
        var configuration = new Dictionary<string, string?>(BothViewers, StringComparer.Ordinal);
        configuration.Remove("EVIDGATE:Viewer:TraceOrigin");
        if (!contentOrigin)
        {
            configuration.Remove("EVIDGATE:Viewer:ContentOrigin");
        }

        await using var world = await StartAsync(configuration);
        await SeedAsync(world, Trace(minute: 1));
        await SeedAsync(world, Report());

        var answer = await ListAsync(world, world.Run);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Select(item => item.GetProperty("view").GetString()).ShouldBe([null, reportView]);
    }

    [Fact]
    public async Task List_OneAttempt_PagesOnlyItsFiles()
    {
        await using var world = await StartAsync(BothViewers);
        var older = await SeedAsync(world, Trace(minute: 1) with { AttemptNo = 2 });
        var newer = await SeedAsync(world, Report(minute: 4) with { AttemptNo = 2 });
        await SeedAsync(world, Trace(minute: 3));
        await SeedAsync(world, Trace(minute: 2) with { ExecutionKey = KeyB, AttemptNo = 2 });
        var filter = $"?execution_key={KeyA}&attempt_no=2&limit=1";

        var first = await ListAsync(world, world.Run, filter);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        Ids(first).ShouldBe([newer]);
        var cursor = first.Body.GetProperty("next_cursor").GetString().ShouldNotBeNull();

        var second = await ListAsync(world, world.Run, filter + "&cursor=" + Uri.EscapeDataString(cursor));

        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        Ids(second).ShouldBe([older]);
        second.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    /// <summary>Five files share one <c>created_at</c>, so the walk also proves the id tie-break.</summary>
    [Fact]
    public async Task List_CursorWalk_SeesEveryFileOnceAcrossEqualTimestamps()
    {
        await using var world = await StartAsync(BothViewers);
        var newest = await SeedAsync(world, Trace(minute: 2));
        var tied = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            tied.Add(await SeedAsync(world, Trace(minute: 1)));
        }

        var oldest = await SeedAsync(world, Trace());

        var walked = new List<Guid>();
        string? cursor = null;
        do
        {
            var answer = await ListAsync(
                world,
                world.Run,
                "?limit=2" + (cursor is null ? string.Empty : "&cursor=" + Uri.EscapeDataString(cursor)));
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
            walked.AddRange(Ids(answer));
            cursor = answer.Body.GetProperty("next_cursor").GetString();
        }
        while (cursor is not null && walked.Count <= 7);

        // PostgreSQL orders a uuid by its bytes, which is the order of its text form.
        walked.ShouldBe(
        [
            newest,
            .. tied.OrderByDescending(id => id.ToString("D"), StringComparer.Ordinal),
            oldest,
        ]);
    }

    [Theory]
    [InlineData("?limit=0", HttpStatusCode.UnprocessableEntity, "limit")]
    [InlineData("?limit=201", HttpStatusCode.UnprocessableEntity, "limit")]
    [InlineData("?limit=01", HttpStatusCode.BadRequest, "limit")]
    [InlineData("?cursor=d.nothing", HttpStatusCode.UnprocessableEntity, "cursor")]
    [InlineData("?execution_key=" + KeyA, HttpStatusCode.UnprocessableEntity, "attempt_no")]
    [InlineData("?attempt_no=1", HttpStatusCode.UnprocessableEntity, "execution_key")]
    [InlineData("?execution_key=" + KeyA + "&attempt_no=0", HttpStatusCode.UnprocessableEntity, "attempt_no")]
    [InlineData("?execution_key=abc&attempt_no=1", HttpStatusCode.UnprocessableEntity, "execution_key")]
    [InlineData(
        "?execution_key=" + KeyA + "&execution_key=" + KeyB + "&attempt_no=1",
        HttpStatusCode.UnprocessableEntity,
        "execution_key")]
    public async Task List_UnusableRequest_IsRefusedAndNamed(string query, HttpStatusCode status, string path)
    {
        await using var world = await StartAsync(BothViewers);

        var answer = await ListAsync(world, world.Run, query);

        answer.Status.ShouldBe(status, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        answer.Body.GetRawText().ShouldContain($"\"{path}\"");
    }

    [Fact]
    public async Task List_UnknownOtherTenantAndSiblingProjectRuns_AreTheOneNotFound()
    {
        await using var world = await StartAsync(BothViewers);
        await SeedAsync(world, Trace());
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("files-sibling"));
        await using var other = await StartAsync(BothViewers);
        await SeedAsync(other, Trace());

        var unknown = await ListAsync(world, Guid.CreateVersion7());
        var foreign = await ListAsync(world, other.Run);
        var own = await ListAsProjectAsync(world, world.Project);
        var narrowed = await ListAsProjectAsync(world, sibling);

        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        Items(own).Length.ShouldBe(1);
        unknown.Status.ShouldBe(HttpStatusCode.NotFound, unknown.ErrorMessage);
        unknown.ErrorCode.ShouldBe("not_found");
        foreach (var answer in new[] { foreign, narrowed })
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe(unknown.ErrorCode);
            answer.ErrorMessage.ShouldBe(unknown.ErrorMessage);
        }
    }

    [Fact]
    public async Task List_WithoutRunRead_IsForbidden()
    {
        await using var world = await StartAsync(BothViewers);

        var answer = await world.Client.SendAsync(
            HttpMethod.Get,
            ListUrl(world.Run),
            TenancyApiFactory.Resolved(serviceOrg: world.Org, servicePermissions: ["run:create"]));

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
    }

    [Fact]
    public async Task List_RunWithoutFiles_IsAnEmptyPage()
    {
        await using var world = await StartAsync(BothViewers);
        await SeedAsync(world, Trace(), await RunRowSeeder.SeedRunAsync(_fixture, world.Database, world.Org, projectId: world.Project));

        var answer = await ListAsync(world, world.Run);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).ShouldBeEmpty();
        answer.Body.GetProperty("next_cursor").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    /// <summary>The page is one statement and the sensitive right one decision, however many rows come back.</summary>
    [Fact]
    public async Task List_Statements_DoNotGrowWithThePage()
    {
        await using var world = await StartAsync(BothViewers);
        await SeedAsync(world, Trace() with { Sensitivity = "sensitive" });
        await ListAsync(world, world.Run);

        var one = await StatementsOfAListAsync(world, rows: 1);
        for (var i = 1; i < 30; i++)
        {
            await SeedAsync(world, Trace(minute: i) with { Sensitivity = "sensitive" });
        }

        var thirty = await StatementsOfAListAsync(world, rows: 30);

        one.Count(IsPageStatement).ShouldBe(1);
        thirty.Count(IsPageStatement).ShouldBe(1);
        thirty.Count(IsRoleLookup).ShouldBe(one.Count(IsRoleLookup));

        static bool IsPageStatement(string statement) =>
            statement.Contains("from public.artifact a", StringComparison.Ordinal);
        static bool IsRoleLookup(string statement) => statement.Contains("membership_role", StringComparison.Ordinal);
    }

    private static async Task<IReadOnlyList<string>> StatementsOfAListAsync(World world, int rows)
    {
        world.Api.Statements.Clear();
        var answer = await ListAsync(world, world.Run, "?limit=200");
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        Items(answer).Length.ShouldBe(rows);

        return world.Api.Statements.Snapshot();
    }

    private async Task<World> StartAsync(IReadOnlyDictionary<string, string?> configuration)
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = _hosts.RealResolverConfigured(database, configuration);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("files"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("files-project"));
        var run = await RunRowSeeder.SeedRunAsync(_fixture, database, org, projectId: project);

        return new World(api, client, database, user, org, project, run);
    }

    private static DateTimeOffset CreatedAt(int minute) =>
        new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(minute);

    private async Task<Guid> SeedAsync(World world, FileSeed file, Guid? run = null)
    {
        var id = Guid.CreateVersion7();
        var runId = run ?? world.Run;
        var objectKey = $"org/{world.Org:D}/project/{world.Project:D}/run/{runId:D}/attempt/"
            + $"{file.ExecutionKey}/{file.AttemptNo}/{id:D}";

        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, "
            + "object_key, media_type, checksum, sensitivity, scan_state, state, bytes, created_at) "
            + string.Create(
                CultureInfo.InvariantCulture,
                $"values ('{id:D}', '{world.Org:D}', '{world.Project:D}', '{runId:D}', '{file.ExecutionKey}', {file.AttemptNo}, '{file.Kind}', ")
            + $"'{objectKey}', '{file.MediaType}', 'sha256:{new string('c', 64)}', '{file.Sensitivity}', '{file.Scan}', "
            + $"'{file.State}', 10, '{CreatedAt(file.Minute).ToString("O", CultureInfo.InvariantCulture)}')");

        return id;
    }

    private static string ListUrl(Guid runId, string query = "") =>
        string.Create(CultureInfo.InvariantCulture, $"/v1/runs/{runId}/artifacts{query}");

    private static Task<ApiAnswer> ListAsync(World world, Guid runId, string query = "", Guid? user = null) =>
        world.Client.SendAsync(
            HttpMethod.Get, ListUrl(runId, query), TenancyApiFactory.Resolved(user: user ?? world.User, orgHeader: world.Org));

    private async Task<ApiAnswer> ListAsProjectAsync(World world, Guid project)
    {
        using var narrowed = TenancyApiFactory.WithPrincipal(
            _fixture.AppConnectionString(world.Database),
            world.Org,
            project,
            RequestPrincipal.Member(world.User));
        using var client = narrowed.CreateClient();

        return await client.SendAsync(
            HttpMethod.Get,
            ListUrl(world.Run),
            TenancyApiFactory.Resolved(user: world.User, orgHeader: world.Org));
    }

    private static JsonElement[] Items(ApiAnswer answer) => [.. answer.Body.GetProperty("items").EnumerateArray()];

    private static Guid[] Ids(ApiAnswer answer) => [.. Items(answer).Select(item => item.GetProperty("artifact_id").GetGuid())];

    private static string[] Keys(JsonElement element) =>
        [.. element.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)];

    private static (Guid Id, string? State, string? View, string? Reason, string? Sensitivity, bool Gated, long? Bytes)
        Describe(JsonElement item) => (
            item.GetProperty("artifact_id").GetGuid(),
            item.GetProperty("state").GetString(),
            item.GetProperty("view").GetString(),
            item.GetProperty("unavailable_reason").GetString(),
            item.GetProperty("sensitivity").GetString(),
            item.GetProperty("content_gated").GetBoolean(),
            item.GetProperty("bytes").ValueKind == JsonValueKind.Null ? null : item.GetProperty("bytes").GetInt64());
}
