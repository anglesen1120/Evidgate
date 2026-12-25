using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The execution profile of a pool: what an admin says runs on its agents, and for which projects.</summary>
public sealed partial class AgentPoolTests
{
    private static readonly string EngineDigest = "sha256:" + new string('3', 64);

    [Fact]
    public async Task AProfile_IsStoredWithItsProjects_Replaced_AndRemoved()
    {
        await using var world = await StartAsync();
        var first = await ProjectAsync(world);
        var second = await ProjectAsync(world);

        var created = await CreateAsync(world, ProfiledBody("nightly", Profile(first)));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        ShouldCarryProfile(created, Profile(first));
        var url = world.Pool(created.Id());
        ShouldCarryProfile(await GetAsync(world, url), Profile(first));
        ShouldCarryProfile(await GetAsync(world, world.Pools), Profile(first), item: 0);

        var both = Profile(first, second);
        var replaced = await PatchAsync(world, url, ProfileChange(both), "\"1\"");
        replaced.Status.ShouldBe(HttpStatusCode.OK, replaced.ErrorMessage);
        replaced.ETag.ShouldBe("\"2\"");
        ProjectIds(replaced).ShouldBe([.. new[] { first, second }.Order()]);

        var removed = await PatchAsync(world, url, """{"execution_profile":null}""", "\"2\"");
        removed.Status.ShouldBe(HttpStatusCode.OK, removed.ErrorMessage);
        removed.ETag.ShouldBe("\"3\"");
        removed.Body.GetProperty("execution_profile").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        (await ProjectRowsAsync(world)).ShouldBe(0);

        var audit = await AuditTextAsync(world);
        audit.ShouldContain("\"fields\": \"execution_profile\"");
        audit.ShouldNotContain("acme/checkout");
    }

    [Theory]
    [InlineData("unknown_member", "/execution_profile/commit", "additional_properties")]
    [InlineData("missing_member", "/execution_profile/limits", "required")]
    [InlineData("not_an_object", "/execution_profile", "invalid_type")]
    [InlineData("no_project", "/execution_profile/project_ids", "invalid_value")]
    [InlineData("repeated_project", "/execution_profile/project_ids", "invalid_value")]
    [InlineData("too_many_projects", "/execution_profile/project_ids", "invalid_value")]
    [InlineData("unknown_project", "/execution_profile/project_ids/1", "unknown_project")]
    [InlineData("other_orgs_project", "/execution_profile/project_ids/0", "unknown_project")]
    [InlineData("deleted_project", "/execution_profile/project_ids/1", "unknown_project")]
    [InlineData("platform", "/execution_profile/platform", "capability_mismatch")]
    [InlineData("engine_family", "/execution_profile/engine/family", "capability_mismatch")]
    [InlineData("engine_version", "/execution_profile/engine/version", "capability_mismatch")]
    [InlineData("secret_allow_path", "/execution_profile/artifact_policy/allow_paths/0", "secret_value_detected")]
    [InlineData("secret_repo", "/execution_profile/repo", "secret_value_detected")]
    [InlineData("plain_http_repo", "/execution_profile/repo", null)]
    [InlineData("floating_image", "/execution_profile/engine/image_digest", null)]
    [InlineData("unknown_nested_member", "/execution_profile/limits", null)]
    [InlineData("queue_timeout_too_long", "/execution_profile/queue_timeout_s", null)]
    [InlineData("repeated_member", "/execution_profile", "invalid_value")]
    public async Task ABadProfile_Is422_NamesTheMember_AndWritesNothing(string shape, string path, string? reason)
    {
        await using var world = await StartAsync();
        var project = await ProjectAsync(world);
        var kept = await CreateAsync(world, CreateBody("kept"));
        var profile = await BadProfileAsync(world, shape, project);

        var created = await CreateAsync(world, $$"""{"pool_key":"refused","concurrency_cap":1,"capability":{{Capability().ToJsonString()}},"execution_profile":{{profile}}}""");
        var changed = await PatchAsync(world, world.Pool(kept.Id()), $$"""{"execution_profile":{{profile}}}""", "\"1\"");

        foreach (var answer in new[] { created, changed })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
            var details = RoleProfileCalls.Details(answer);
            details.ShouldNotBeEmpty();
            var blamed = details.Where(detail => detail.Path!.StartsWith(path, StringComparison.Ordinal)).ToList();
            blamed.ShouldNotBeEmpty(answer.Body.GetRawText());
            if (reason is not null)
            {
                blamed[0].Reason.ShouldBe(reason);
            }

            answer.Body.GetRawText().ShouldNotContain(JobSpecSamples.SecretValue);
        }

        (await PoolCountAsync(world)).ShouldBe(1);
        (await ProjectRowsAsync(world)).ShouldBe(0);
        (await GetAsync(world, world.Pool(kept.Id()))).ETag.ShouldBe("\"1\"");
    }

    [Fact]
    public async Task AChangeWithAProfile_IsJudgedByTheCapabilityItBrings_AndAStaleOneIs412()
    {
        await using var world = await StartAsync();
        var project = await ProjectAsync(world);
        var created = await CreateAsync(world, CreateBody("nightly"));
        var url = world.Pool(created.Id());
        var windows = Profile(project);
        windows["platform"] = "windows";

        var alone = await PatchAsync(world, url, ProfileChange(windows), "\"1\"");
        alone.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, alone.ErrorMessage);

        var together = new JsonObject
        {
            ["capability"] = Capability(document => document["platforms"] = new JsonArray("windows")),
            ["execution_profile"] = windows.DeepClone(),
        }.ToJsonString();
        var accepted = await PatchAsync(world, url, together, "\"1\"");
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.ErrorMessage);

        var stale = await PatchAsync(world, url, ProfileChange(Profile(project)), "\"1\"");
        stale.Status.ShouldBe(HttpStatusCode.PreconditionFailed, stale.ErrorMessage);
        ShouldCarryProfile(await GetAsync(world, url), windows);
    }

    [Fact]
    public async Task ACallerWithoutPoolWrite_ChangesNothingThatRuns()
    {
        await using var world = await StartAsync();
        var project = await ProjectAsync(world);
        var created = await CreateAsync(world, ProfiledBody("nightly", Profile(project)));
        var reader = await AddMemberAsync(_fixture, world.Database, world.Org, "test_maintainer");
        var member = TenancyApiFactory.Resolved(user: reader, orgHeader: world.Org);
        var other = Profile(project);
        other["repo"] = "https://github.com/acme/storefront";

        var answer = await PatchAsync(world, world.Pool(created.Id()), ProfileChange(other), "\"1\"", member);

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.ErrorMessage);
        ShouldCarryProfile(await GetAsync(world, world.Pool(created.Id())), Profile(project));
    }

    [Fact]
    public async Task TheDatabase_KeepsAProjectListInsideItsOrganization()
    {
        await using var world = await StartAsync();
        var project = await ProjectAsync(world);
        var pool = (await CreateAsync(world, ProfiledBody("nightly", Profile(project)))).Id();
        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("pool"));
        var foreign = await CreateProjectAsync(world.Client, otherUser, otherOrg, Unique.Slug("prj"));

        var crossed = await Should.ThrowAsync<PostgresException>(() => _fixture.ExecuteAsync(
            world.Database,
            $"insert into public.agent_pool_project (id, org_id, pool_id, project_id) values ('{Guid.CreateVersion7()}', '{world.Org}', '{pool}', '{foreign}')"));
        crossed.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossed.ConstraintName.ShouldBe("agent_pool_project_project_fk");

        await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);
        var rewritten = await app.CaptureErrorAsync(
            "update public.agent_pool_project set project_id = project_id where org_id = @org_id", ("org_id", world.Org));
        rewritten.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        await using var stranger = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), otherOrg);
        (await stranger.ScalarAsync<long>("select count(*) from public.agent_pool_project")).ShouldBe(0);
    }

    [Fact]
    public async Task ProfileText_ReachesNoLogTraceMetricOrAuditRow()
    {
        using var telemetry = new CapturedTelemetry();
        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Logging:LogLevel:Default"] = "Trace" };
        await using var world = await StartAsync(
            configuration, services => services.AddLogging(logging => logging.AddProvider(telemetry)));
        var profile = Profile(await ProjectAsync(world));
        profile["repo"] = "https://github.com/acme/canary-repository";
        profile["artifact_policy"]!["allow_paths"] = new JsonArray("canary-folder");

        var created = await CreateAsync(world, ProfiledBody("marked", profile));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var changed = await PatchAsync(world, world.Pool(created.Id()), ProfileChange(profile), "\"1\"");
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);

        telemetry.Lines.ShouldContain(line => line.StartsWith("span ", StringComparison.Ordinal)
            && line.Contains("CreateAgentPoolCommand", StringComparison.Ordinal));
        telemetry.Lines.ShouldNotContain(line => line.Contains("canary-", StringComparison.Ordinal));
        (await AuditTextAsync(world)).ShouldNotContain("canary-");
    }

    private static Task<Guid> ProjectAsync(World world) =>
        CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("prj"));

    internal static JsonObject Profile(params Guid[] projects) => new()
    {
        ["project_ids"] = new JsonArray([.. projects.Select(id => JsonValue.Create(id.ToString("D")))]),
        ["repo"] = JobSpecSamples.Repo,
        ["engine"] = new JsonObject { ["family"] = "playwright", ["version"] = "1.55.0", ["image_digest"] = EngineDigest },
        ["platform"] = "linux",
        ["side_effecting"] = false,
        ["queue_timeout_s"] = 600,
        ["execution_timeout_s"] = 900,
        ["limits"] = new JsonObject { ["memory_mb"] = 2048, ["wall_clock_s"] = 900 },
        ["secret_refs"] = new JsonArray(),
        ["artifact_policy"] = new JsonObject
        {
            ["allow_paths"] = new JsonArray("test-results"),
            ["max_bytes"] = 10_485_760,
            ["kinds"] = new JsonArray("trace"),
            ["default_sensitivity"] = "normal",
        },
        ["prepare"] = new JsonArray(new JsonObject { ["operation"] = "install_dependencies", ["params"] = new JsonObject() }),
    };

    private static string ProfiledBody(string poolKey, JsonObject profile)
    {
        var body = JsonNode.Parse(CreateBody(poolKey))!.AsObject();
        body["execution_profile"] = profile.DeepClone();

        return body.ToJsonString();
    }

    private static string ProfileChange(JsonObject profile) =>
        new JsonObject { ["execution_profile"] = profile.DeepClone() }.ToJsonString();

    private async Task<string> BadProfileAsync(World world, string shape, Guid project)
    {
        var profile = Profile(project);
        switch (shape)
        {
            case "unknown_member": profile["commit"] = JobSpecSamples.Commit; break;
            case "missing_member": profile.Remove("limits"); break;
            case "not_an_object": return "\"profile\"";
            case "no_project": profile["project_ids"] = new JsonArray(); break;
            case "repeated_project": profile = Profile(project, project); break;
            case "too_many_projects": profile = Profile([.. Enumerable.Range(0, 51).Select(_ => Guid.CreateVersion7())]); break;
            case "unknown_project": profile = Profile(project, Guid.CreateVersion7()); break;
            case "deleted_project":
                var gone = await ProjectAsync(world);
                await _fixture.ExecuteAsync(world.Database, $"update public.project set status = 'deleted' where id = '{gone:D}'");
                profile = Profile(project, gone);
                break;
            case "other_orgs_project":
                var user = Guid.CreateVersion7();
                var org = await CreateOrgAsync(world.Client, user, Unique.Slug("pool"));
                profile = Profile(await CreateProjectAsync(world.Client, user, org, Unique.Slug("prj")));
                break;
            case "platform": profile["platform"] = "windows"; break;
            case "engine_family": profile["engine"]!["family"] = "cypress"; break;
            case "engine_version": profile["engine"]!["version"] = "1.55.1"; break;
            case "secret_allow_path": profile["artifact_policy"]!["allow_paths"] = new JsonArray(JobSpecSamples.SecretValue); break;
            case "secret_repo": profile["repo"] = "https://github.com/acme/" + JobSpecSamples.SecretValue; break;
            case "plain_http_repo": profile["repo"] = "http://github.com/acme/checkout"; break;
            case "floating_image": profile["engine"]!["image_digest"] = "latest"; break;
            case "unknown_nested_member": profile["limits"]!["gpu"] = 1; break;
            case "queue_timeout_too_long": profile["queue_timeout_s"] = 604_801; break;
            case "repeated_member":
                return profile.ToJsonString().Replace(
                    "\"memory_mb\":2048", "\"memory_mb\":1,\"memory_mb\":2048", StringComparison.Ordinal);
            default: throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
        }

        return profile.ToJsonString();
    }

    private static void ShouldCarryProfile(ApiAnswer answer, JsonObject expected, int? item = null)
    {
        var holder = item is { } index ? answer.Body.GetProperty("items")[index] : answer.Body;
        var actual = JsonNode.Parse(holder.GetProperty("execution_profile").GetRawText());

        JsonNode.DeepEquals(actual, expected).ShouldBeTrue(answer.Body.GetRawText());
    }

    private static Guid[] ProjectIds(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("execution_profile").GetProperty("project_ids").EnumerateArray().Select(id => id.GetGuid())];

    private Task<long> ProjectRowsAsync(World world) => _fixture.ScalarAsync<long>(
        world.Database, $"select count(*) from public.agent_pool_project where org_id = '{world.Org:D}'");

    private Task<string> AuditTextAsync(World world) => _fixture.ScalarAsync<string>(
        world.Database,
        $"select json_agg(to_jsonb(a))::text from public.audit_log a where a.org_id = '{world.Org:D}' and a.action like 'agent_pool.%'");
}
