using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

public sealed partial class AgentRunCreateTests
{
    [Fact]
    public async Task AgentMember_BadShape_IsRequestInvalid_BeforeAnyRead()
    {
        await using var world = await RunCreationTests.StartRefusalWorldAsync(_fixture, hosts: _hosts);
        var manifest = world.ManifestId.ToString("D");
        var cases = new (string Body, string Path, string Reason)[]
        {
            ($$"""{"manifest_id":"{{manifest}}","agent":null}""", "/agent", "invalid_value"),
            ($$"""{"manifest_id":"{{manifest}}","agent":[]}""", "/agent", "invalid_value"),
            ($$"""{"manifest_id":"{{manifest}}","agent":"nightly"}""", "/agent", "invalid_value"),
            ($$"""{"manifest_id":"{{manifest}}","agent":{} }""", "/agent/pool_key", "invalid_value"),
            ($$"""{"manifest_id":"{{manifest}}","agent":{"pool_key":7} }""", "/agent/pool_key", "invalid_value"),
            ($$"""{"manifest_id":"{{manifest}}","agent":{"pool_key":"Bad Key"} }""", "/agent/pool_key", "invalid_value"),
            ($$"""{"manifest_id":"{{manifest}}","agent":{"pool_key":"nightly","extra":true} }""", "/agent/extra", "additional_properties"),
        };
        foreach (var (body, path, reason) in cases)
        {
            var answer = await RunCreationTests.CreateRunAsync(world, body);
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, body);
            answer.ErrorCode.ShouldBe("request_invalid");
            var detail = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
                .Single(item => item.GetProperty("path").GetString() == path);
            detail.GetProperty("reason").GetString().ShouldBe(reason);
        }

        (await ScalarAsync<long>(world, $"select count(*) from public.run where org_id = '{world.Org:D}'")).ShouldBe(0);
        (await JobCountAsync(world)).ShouldBe(0);
        (await SpecCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task UnknownForeignAndUnlistedPoolKeys_AreAgentPoolUnknown_AndWriteNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await ShouldRefuseAsync(world, AgentRunBody(manifestId, "missing"), "agent_pool_unknown");

        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "sibling");
        await CreatePoolAsync(world.Client, world.Admin, world.Org, "sibling-only", AgentPoolTests.Profile(sibling));
        await ShouldRefuseAsync(world, AgentRunBody(manifestId, "sibling-only"), "agent_pool_unknown");

        var otherUser = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(world.Client, otherUser, Unique.Slug("other"));
        var otherProject = await CreateProjectAsync(world.Client, otherUser, otherOrg, "checkout");
        await CreatePoolAsync(
            world.Client,
            TenancyApiFactory.Resolved(user: otherUser, orgHeader: otherOrg),
            otherOrg,
            "foreign",
            AgentPoolTests.Profile(otherProject));
        await ShouldRefuseAsync(world, AgentRunBody(manifestId, "foreign"), "agent_pool_unknown");
    }

    [Fact]
    public async Task ProjectScopedCiToken_OnAProjectThePoolDoesNotList_IsAgentPoolUnknown()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var sibling = await CreateProjectAsync(world.Client, world.User, world.Org, "sibling");
        await CreatePoolAsync(world.Client, world.Admin, world.Org, "sibling-only", AgentPoolTests.Profile(sibling));
        var body = AgentRunBody(manifestId, "sibling-only");

        var ciHost = TenancyApiFactory.Ci(_fixture.AppConnectionString(world.Database));
        try
        {
            using var anonymous = ciHost.CreateClient();
            var (secret, _) = await IngestBearer.CreateTokenAsync(anonymous, world.Admin, world.Project, "pipeline");
            using var ciClient = await IngestBearer.BearerClientAsync(ciHost, anonymous, secret);
            var answer = await ciClient.SendRawAsync(
                HttpMethod.Post,
                $"/v1/projects/{world.Project:D}/runs",
                _ => { },
                body.ToJsonString(),
                NewKey());
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("agent_pool_unknown");

            // The same token scoped to another project never reaches the pool at all.
            var (foreignSecret, _) = await IngestBearer.CreateTokenAsync(anonymous, world.Admin, sibling, "other");
            using var foreignClient = await IngestBearer.BearerClientAsync(ciHost, anonymous, foreignSecret);
            var foreign = await foreignClient.SendRawAsync(
                HttpMethod.Post,
                $"/v1/projects/{world.Project:D}/runs",
                _ => { },
                body.ToJsonString(),
                NewKey());
            foreign.Status.ShouldBe(HttpStatusCode.Forbidden, foreign.ErrorMessage);
            foreign.ErrorCode.ShouldBe("project_scope_mismatch");
        }
        finally
        {
            await ciHost.DisposeAsync();
        }

        await AssertNoAgentRowsAsync(world);
    }

    [Fact]
    public async Task PoolWithoutAProfile_AndADisabledPool_AreRefused()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolWithoutProfileAsync(world, "bare");
        await ShouldRefuseAsync(world, AgentRunBody(manifestId, "bare"), "agent_pool_no_profile");

        var disabledId = await CreatePoolAsync(world, "disabled", AgentPoolTests.Profile(world.Project));
        var disabled = await PatchPoolAsync(world, disabledId, """{"state":"disabled"}""", "\"1\"");
        disabled.Status.ShouldBe(HttpStatusCode.OK, disabled.ErrorMessage);
        await ShouldRefuseAsync(
            world,
            AgentRunBody(manifestId, "disabled"),
            "agent_pool_unmatched",
            "/agent/pool_key",
            "pool_disabled");
    }

    [Fact]
    public async Task UnsupportedProtocolMajor_AndMismatchedEngine_AreRefused()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var protocolId = await CreatePoolAsync(world, "major", AgentPoolTests.Profile(world.Project));
        await ExecuteAsync(
            world,
            $"update public.agent_pool set capability = jsonb_set(capability, '{{protocol,major}}', '2'::jsonb) where org_id = '{world.Org:D}' and id = '{protocolId:D}'");
        await ShouldRefuseAsync(
            world,
            AgentRunBody(manifestId, "major"),
            "unsupported_protocol_major",
            "/agent/pool_key",
            "protocol_major");

        var engineId = await CreatePoolAsync(world, "engine", AgentPoolTests.Profile(world.Project));
        await ExecuteAsync(
            world,
            $"update public.agent_pool set capability = jsonb_set(capability, '{{engine,version}}', '\"1.56.0\"'::jsonb) where org_id = '{world.Org:D}' and id = '{engineId:D}'");
        await ShouldRefuseAsync(
            world,
            AgentRunBody(manifestId, "engine"),
            "agent_pool_unmatched",
            "/agent/pool_key",
            "engine_version");
    }

    [Fact]
    public async Task EveryCapabilityClauseThePoolNoLongerMeets_IsRefusedByName()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var changes = new (string Key, string Path, string Value, string Reason)[]
        {
            ("ingest", "{mode}", "\"ingest_only\"", "ingest_only"),
            ("family", "{engine,family}", "\"pytest\"", "engine_family"),
            ("platform", "{platforms}", "[\"windows\"]", "platform"),
            ("cancel", "{supports,cancel}", "false", "cancel"),
        };
        foreach (var (key, path, value, reason) in changes)
        {
            var poolId = await CreatePoolAsync(world, key, AgentPoolTests.Profile(world.Project));
            await ExecuteAsync(
                world,
                $"update public.agent_pool set capability = jsonb_set(capability, '{path}', '{value}'::jsonb) where org_id = '{world.Org:D}' and id = '{poolId:D}'");

            await ShouldRefuseAsync(world, AgentRunBody(manifestId, key), "agent_pool_unmatched", "/agent/pool_key", reason);
        }
    }

    [Fact]
    public async Task EveryProfileMember_InTheRunBody_IsAnUnknownMember()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
        foreach (var (member, value) in AgentPoolTests.Profile(world.Project))
        {
            var top = AgentRunBody(manifestId, "nightly");
            top[member] = value!.DeepClone();
            await ShouldRefuseAsync(world, top, "request_invalid", $"/{member}", "additional_properties");

            var inside = AgentRunBody(manifestId, "nightly");
            inside["agent"]![member] = value.DeepClone();
            await ShouldRefuseAsync(world, inside, "request_invalid", $"/agent/{member}", "additional_properties");
        }
    }

    [Fact]
    public async Task ProfileRequirements_ForkCommitBuildAndDigest_AreRefused()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));

        var fork = AgentRunBody(manifestId, "nightly");
        fork["ref"] = new JsonObject { ["kind"] = "branch", ["name"] = "main", ["is_fork"] = true };
        await ShouldRefuseAsync(world, fork, "agent_run_fork");

        var noCommit = AgentRunBody(manifestId, "nightly");
        noCommit["ref"]!.AsObject().Remove("head_sha");
        await ShouldRefuseAsync(world, noCommit, "agent_run_commit_required", "/ref/head_sha", "required");

        var noBuild = AgentRunBody(manifestId, "nightly");
        noBuild.Remove("components");
        await ShouldRefuseAsync(world, noBuild, "agent_run_build_required", "/components", "required");

        var nonDigest = AgentRunBody(manifestId, "nightly");
        nonDigest["components"] = new JsonObject { ["api"] = "42" };
        await ShouldRefuseAsync(world, nonDigest, "agent_run_build_required", "/components", "required");

        var ambiguous = AgentRunBody(manifestId, "nightly");
        ambiguous["components"] = new JsonObject
        {
            ["api"] = JobSpecSamples.AppDigest,
            ["web"] = JobSpecSamples.SecondaryDigest,
        };
        var answer = await CreateAgentRunAsync(world, ambiguous);
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("agent_run_build_ambiguous");
        answer.ErrorMessage.ShouldNotBeNull().ShouldContain("2");
        await AssertNoAgentRowsAsync(world);
    }

    [Fact]
    public async Task ExecutionTimeoutLongerThanCollection_AndMultiShardManifests_AreRefused()
    {
        await using var oneShard = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(oneShard);
        var slow = AgentPoolTests.Profile(oneShard.Project);
        slow["execution_timeout_s"] = 7_201;
        await CreatePoolAsync(oneShard, "slow", slow);
        await ShouldRefuseAsync(
            oneShard,
            AgentRunBody(manifestId, "slow"),
            "agent_run_timeout_too_long",
            "/execution_timeout_s",
            "invalid_value");

        await using var twoShards = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        await CreatePoolAsync(twoShards, "nightly", AgentPoolTests.Profile(twoShards.Project));
        await ShouldRefuseAsync(
            twoShards,
            AgentRunBody(twoShards.ManifestId, "nightly"),
            "agent_run_shards_unsupported",
            "/shard_plan/shards",
            "invalid_value");
    }

    [Fact]
    public async Task UndeclaredSecretReference_IsJobSpecInvalid_AndLeavesNoRows()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var profile = AgentPoolTests.Profile(world.Project);
        profile["secret_refs"] = new JsonArray("secret:UNDECLARED");
        await CreatePoolAsync(world, "secretive", profile);

        await ShouldRefuseAsync(
            world,
            AgentRunBody(manifestId, "secretive"),
            "job_spec_invalid",
            "/secret_refs/0",
            "secret_ref_undeclared");
    }

    private static async Task CreatePoolWithoutProfileAsync(World world, string key)
    {
        var body = new JsonObject
        {
            ["pool_key"] = key,
            ["concurrency_cap"] = 1,
            ["capability"] = Capability(),
        };
        var answer = await RoleProfileCalls.SendAsync(
            world.Client, world.Admin, HttpMethod.Post, $"/v1/orgs/{world.Org:D}/agent-pools", body.ToJsonString());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
    }

    private static Task<ApiAnswer> PatchPoolAsync(World world, Guid poolId, string body, string ifMatch) =>
        RoleProfileCalls.SendAsync(
            world.Client,
            world.Admin,
            HttpMethod.Patch,
            $"/v1/orgs/{world.Org:D}/agent-pools/{poolId:D}",
            body,
            ifMatch);
}
