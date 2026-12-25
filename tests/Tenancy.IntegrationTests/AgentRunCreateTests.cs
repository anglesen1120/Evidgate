using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Agent jobs on run create and rerun through the real host and PostgreSQL: one queued job built from the pool's
/// execution profile and the run's pins, in the run's transaction. Refusals are in <c>AgentRunCreateTests.Refusals.cs</c>,
/// the agent's side of a created run in <c>AgentRunCreateTests.EndToEnd.cs</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentRunCreateTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;
    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public async Task AgentRun_CreatesOneQueuedJob_WithTheProfileJoinedToTheRunPins()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var profile = AgentPoolTests.Profile(world.Project);
        profile["side_effecting"] = true;
        var poolId = await CreatePoolAsync(world, "nightly", profile);
        var body = AgentRunBody(manifestId, "nightly");

        var created = await CreateAgentRunAsync(world, body);

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        (await ScalarAsync<string>(world, $"select origin from public.run where org_id = '{world.Org:D}' and id = '{runId:D}'")).ShouldBe("ci");
        (await JobCountAsync(world)).ShouldBe(1);
        (await SpecCountAsync(world)).ShouldBe(1);
        (await ScalarAsync<string>(world, $"select state from public.job where org_id = '{world.Org:D}'")).ShouldBe("queued");
        (await ScalarAsync<Guid>(world, $"select run_id from public.job where org_id = '{world.Org:D}'")).ShouldBe(runId);
        (await ScalarAsync<Guid>(world, $"select pool_id from public.job where org_id = '{world.Org:D}'")).ShouldBe(poolId);
        (await ScalarAsync<string>(world, $"select shard_id from public.job where org_id = '{world.Org:D}'")).ShouldBe("shard-1");
        (await ScalarAsync<string>(world, $"select side_effecting::text from public.job where org_id = '{world.Org:D}'")).ShouldBe("true");
        (await ScalarAsync<string>(world, $"select run_namespace from public.job where org_id = '{world.Org:D}'")).ShouldBe(JobSpec.NamespaceOf(runId));
        (await ScalarAsync<string>(world, $"select (j.queue_timeout_at <= r.created_at + interval '601 seconds' and j.queue_timeout_at <= r.collection_deadline_at)::text from public.job j join public.run r on r.org_id = j.org_id and r.id = j.run_id where j.org_id = '{world.Org:D}'")).ShouldBe("true");

        var requirement = JsonDocument.Parse(await ScalarAsync<string>(world, $"select capability_requirement::text from public.job where org_id = '{world.Org:D}'")).RootElement;
        requirement.GetProperty("engine_family").GetString().ShouldBe("playwright");
        requirement.GetProperty("engine_version").GetString().ShouldBe("1.55.0");
        requirement.GetProperty("platform").GetString().ShouldBe("linux");
        requirement.GetProperty("protocol_major").GetInt32().ShouldBe(1);
        requirement.GetProperty("needs_cancel").GetBoolean().ShouldBeTrue();

        var expected = ExpectedJobSpec(world, runId, profile);
        (await ScalarAsync<string>(world, $"select job_spec_hash from public.job where org_id = '{world.Org:D}'")).ShouldBe(expected.Hash);
        (await ScalarAsync<string>(world, $"select job_spec_hash from public.job_spec where org_id = '{world.Org:D}'")).ShouldBe(expected.Hash);
        var stored = await ScalarAsync<string>(world, $"select spec::text from public.job_spec where org_id = '{world.Org:D}'");
        Encoding.UTF8.GetString(JobSpecCodec.Canonicalize(stored)).ShouldBe(expected.Canonical);
    }

    [Fact]
    public async Task QueueDeadline_IsTheEarlierOfTheProfileTimeoutAndTheRunDeadline()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var profile = AgentPoolTests.Profile(world.Project);
        profile["queue_timeout_s"] = 604_800;
        await CreatePoolAsync(world, "long-queue", profile);

        var created = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "long-queue"));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        (await ScalarAsync<string>(world, $"select (j.queue_timeout_at = r.collection_deadline_at)::text from public.job j join public.run r on r.org_id = j.org_id and r.id = j.run_id where j.org_id = '{world.Org:D}'")).ShouldBe("true");
    }

    [Fact]
    public async Task CreateWithoutAgent_WritesNoJob_AndReportsNullAgentPool()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);

        var created = await RunCreationTests.CreateRunAsync(world, RunCreationTests.RunBody(manifestId));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        (await JobCountAsync(world)).ShouldBe(0);
        (await SpecCountAsync(world)).ShouldBe(0);
        var read = await world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}", world.Admin);
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.Body.GetProperty("agent_pool").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task AgentPoolReadModel_IsVisibleWithPoolRead_AndHiddenWithoutIt()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
        var created = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "nightly"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        var adminRead = await world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}", world.Admin);
        adminRead.Status.ShouldBe(HttpStatusCode.OK, adminRead.ErrorMessage);
        adminRead.Body.GetProperty("agent_pool").GetProperty("pool_key").GetString().ShouldBe("nightly");

        var viewer = await AddMemberAsync(_fixture, world.Database, world.Org, "viewer");
        var hidden = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/runs/{runId:D}",
            TenancyApiFactory.Resolved(user: viewer, orgHeader: world.Org));
        hidden.Status.ShouldBe(HttpStatusCode.OK, hidden.ErrorMessage);
        var hiddenPool = hidden.Body.GetProperty("agent_pool");
        hiddenPool.ValueKind.ShouldBe(JsonValueKind.Object);
        hiddenPool.GetProperty("pool_key").ValueKind.ShouldBe(JsonValueKind.Null);

        var maintainer = await AddMemberAsync(_fixture, world.Database, world.Org, "test_maintainer");
        var visible = await world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/runs/{runId:D}",
            TenancyApiFactory.Resolved(user: maintainer, orgHeader: world.Org));
        visible.Status.ShouldBe(HttpStatusCode.OK, visible.ErrorMessage);
        visible.Body.GetProperty("agent_pool").GetProperty("pool_key").GetString().ShouldBe("nightly");
    }

    [Fact]
    public async Task IdempotentReplay_AnswersTheFirstRun_WithNoSecondJob()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
        var body = AgentRunBody(manifestId, "nightly");
        var key = NewKey();

        var first = await CreateAgentRunAsync(world, body, key);
        var replay = await CreateAgentRunAsync(world, body, key);

        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id("run_id").ShouldBe(first.Id("run_id"));
        (await ScalarAsync<long>(world, $"select count(*) from public.run where org_id = '{world.Org:D}'")).ShouldBe(1);
        (await JobCountAsync(world)).ShouldBe(1);
        (await SpecCountAsync(world)).ShouldBe(1);
    }

    [Fact]
    public async Task RerunOfAnAgentRun_FullCreatesASecondJob_AndFailedSubsetIsRefused()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var profile = AgentPoolTests.Profile(world.Project);
        await CreatePoolAsync(world, "nightly", profile);
        var parentAnswer = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "nightly"));
        parentAnswer.Status.ShouldBe(HttpStatusCode.Created, parentAnswer.ErrorMessage);
        var parent = parentAnswer.Id("run_id");

        var subset = await world.Client.SendRawAsync(
            HttpMethod.Post,
            $"/v1/runs/{parent:D}/rerun",
            world.Admin,
            """{"rerun_scope":"failed_subset"}""",
            NewKey());
        subset.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, subset.ErrorMessage);
        subset.ErrorCode.ShouldBe("agent_run_rerun_scope");
        (await JobCountAsync(world)).ShouldBe(1);

        var full = await world.Client.SendRawAsync(
            HttpMethod.Post,
            $"/v1/runs/{parent:D}/rerun",
            world.Admin,
            """{"rerun_scope":"full"}""",
            NewKey());
        full.Status.ShouldBe(HttpStatusCode.Created, full.ErrorMessage);
        var child = full.Id("run_id");
        child.ShouldNotBe(parent);
        (await JobCountAsync(world)).ShouldBe(2);
        (await SpecCountAsync(world)).ShouldBe(2);
        (await ScalarAsync<string>(world, $"select origin from public.run where org_id = '{world.Org:D}' and id = '{child:D}'")).ShouldBe("ci");
        (await ScalarAsync<string>(world, $"select job_spec_hash from public.job where org_id = '{world.Org:D}' and run_id = '{child:D}'")).ShouldBe(ExpectedJobSpec(world, child, profile).Hash);
    }

    [Fact]
    public async Task CancelOfAQueuedAgentRun_CancelsItsQueuedJob()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
        var created = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "nightly"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        var canceled = await CancelRunTestData.CancelAsync(world, runId, reason: null);

        canceled.Status.ShouldBe(HttpStatusCode.Accepted, canceled.ErrorMessage);
        (await ScalarAsync<string>(world, $"select state from public.run where org_id = '{world.Org:D}' and id = '{runId:D}'")).ShouldBe("canceled");
        (await ScalarAsync<string>(world, $"select state from public.job where org_id = '{world.Org:D}' and run_id = '{runId:D}'")).ShouldBe("canceled");
        (await ScalarAsync<long>(world, $"select count(*) from public.job_lease where org_id = '{world.Org:D}' and outcome = 'active'")).ShouldBe(0);
    }

    [Fact]
    public async Task FailureAfterTheRunInsert_LeavesNoRunJobOrJobSpec()
    {
        await _fixture.StartDedicatedAsync(async database =>
        {
            await using var world = await RunCreationTests.StartAsync(_fixture, database: database);
            var manifestId = await UploadOneShardAsync(world);
            await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
            await ExecuteAsync(
                world,
                """
                create function public.injected_job_failure() returns trigger language plpgsql as $$
                begin
                    raise exception 'injected job insert failure';
                end $$;
                create trigger injected_job_failure before insert on public.job
                  for each row execute function public.injected_job_failure();
                """);

            var answer = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "nightly"));

            answer.Status.ShouldBe(HttpStatusCode.InternalServerError);
            await AssertNoAgentRowsAsync(world);
            return true;
        });
    }

    private static async Task<Guid> UploadOneShardAsync(World world)
    {
        var manifest = RunCreationTests.Manifest(world.SuiteRevision, world.Cases, variants: 2, shards: 1);
        manifest["environment_revision_id"] = world.EnvironmentRevision.ToString();
        return await RunCreationTests.UploadAsync(world.Client, world.Admin, world.Project, manifest);
    }

    private static JsonObject AgentRunBody(Guid manifestId, string poolKey) => new()
    {
        ["manifest_id"] = manifestId.ToString("D"),
        ["ref"] = new JsonObject { ["kind"] = "branch", ["name"] = "main", ["head_sha"] = JobSpecSamples.Commit, ["is_fork"] = false },
        ["components"] = new JsonObject { ["api"] = JobSpecSamples.AppDigest, ["web"] = JobSpecSamples.AppDigest },
        ["agent"] = new JsonObject { ["pool_key"] = poolKey },
    };

    private static Task<ApiAnswer> CreateAgentRunAsync(World world, JsonObject body, string? key = null) =>
        world.Client.SendRawAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/runs",
            world.Admin,
            body.ToJsonString(),
            key ?? NewKey());

    private static async Task<Guid> CreatePoolAsync(World world, string key, JsonObject profile) =>
        await CreatePoolAsync(world.Client, world.Admin, world.Org, key, profile);

    private static async Task<Guid> CreatePoolAsync(
        HttpClient client, Action<HttpRequestHeaders> caller, Guid org, string key, JsonObject profile)
    {
        var body = new JsonObject
        {
            ["pool_key"] = key,
            ["concurrency_cap"] = 1,
            ["capability"] = Capability(),
            ["execution_profile"] = profile.DeepClone(),
        };
        var answer = await RoleProfileCalls.SendAsync(client, caller, HttpMethod.Post, $"/v1/orgs/{org:D}/agent-pools", body.ToJsonString());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);

        return answer.Id();
    }

    private static JsonObject Capability() => new()
    {
        ["protocol"] = new JsonObject { ["major"] = 1, ["minor"] = 0 },
        ["engine"] = new JsonObject { ["family"] = "playwright", ["version"] = "1.55.0" },
        ["platforms"] = new JsonArray("linux"),
        ["supports"] = new JsonObject
        {
            ["discovery"] = true,
            ["step_events"] = true,
            ["retry"] = true,
            ["cancel"] = true,
        },
        ["mode"] = "full",
    };

    // Written out here, not built by the server's mapping, so a swapped or dropped member fails the comparison.
    private static (string Hash, string Canonical) ExpectedJobSpec(World world, Guid runId, JsonObject profile)
    {
        var document = profile.DeepClone().AsObject();
        document.Remove("project_ids");
        document.Remove("platform");
        document["schema_version"] = 1;
        document["run_namespace"] = $"run-{runId:n}";
        document["commit"] = JobSpecSamples.Commit;
        document["suite_revision_id"] = world.SuiteRevision.ToString("D");
        document["app_digest"] = JobSpecSamples.AppDigest;
        document["environment_revision_id"] = world.EnvironmentRevision.ToString("D");
        document["execute"] = Phase("run_tests", new JsonObject { ["selectors"] = new JsonArray() });
        document["collect"] = Phase("collect_artifacts", []);
        document["cleanup"] = Phase("remove_run_data", []);
        var canonical = JobSpecCodec.Canonicalize(document.ToJsonString());

        return (JobSpecCodec.Hash(canonical), JobSpecCodec.Text(canonical));
    }

    private static JsonArray Phase(string operation, JsonObject parameters) =>
        new(new JsonObject { ["operation"] = operation, ["params"] = parameters });

    private Task<long> JobCountAsync(World world) =>
        ScalarAsync<long>(world, $"select count(*) from public.job where org_id = '{world.Org:D}'");

    private Task<long> SpecCountAsync(World world) =>
        ScalarAsync<long>(world, $"select count(*) from public.job_spec where org_id = '{world.Org:D}'");

    private Task<T> ScalarAsync<T>(World world, string sql) => _fixture.ScalarAsync<T>(world.Database, sql);

    private Task ExecuteAsync(World world, string sql) => _fixture.ExecuteAsync(world.Database, sql);

    private async Task AssertNoAgentRowsAsync(World world)
    {
        await RunCreationTests.AssertNoRunRowsAsync(_fixture, world);
        (await JobCountAsync(world)).ShouldBe(0);
        (await SpecCountAsync(world)).ShouldBe(0);
    }

    private async Task ShouldRefuseAsync(World world, JsonObject body, string code, string? path = null, string? reason = null)
    {
        var answer = await CreateAgentRunAsync(world, body);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(code);
        if (path is not null)
        {
            var details = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
                .Select(detail => (Path: detail.GetProperty("path").GetString(), Reason: detail.GetProperty("reason").GetString()))
                .ToList();
            details.Any(detail => detail.Path == path && (reason is null || detail.Reason == reason))
                .ShouldBeTrue(answer.Body.GetRawText());
        }

        await AssertNoAgentRowsAsync(world);
    }
}
