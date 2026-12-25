using System.Net;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance of the agent-run fork refusal: an agent create must state <c>ref.is_fork: false</c>; omitted, no ref
/// block, null and true are refused with no run, job spec, job, producer slot or usage row; false creates the run.
/// </summary>
public sealed partial class AgentRunCreateTests
{
    [Theory]
    [InlineData("omitted")]
    [InlineData("no_ref")]
    [InlineData("true")]
    public async Task AgentRun_WithoutExplicitIsForkFalse_IsAgentRunFork_AndWritesNothing(string shape)
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
        var body = AgentRunBody(manifestId, "nightly");
        switch (shape)
        {
            case "omitted":
                body["ref"]!.AsObject().Remove("is_fork");
                break;
            case "no_ref":
                body.Remove("ref");
                break;
            default:
                body["ref"]!["is_fork"] = true;
                break;
        }

        var answer = await CreateAgentRunAsync(world, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("agent_run_fork");
        answer.ErrorMessage.ShouldNotBeNull().ShouldContain("ref.is_fork: false");
        var detail = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Single(item => item.GetProperty("path").GetString() == "/ref/is_fork");
        detail.GetProperty("reason").GetString().ShouldBe("required");
        await AssertNoRunJobSpecJobSlotOrUsageAsync(world);
    }

    [Fact]
    public async Task AgentRun_WithNullIsFork_IsRequestInvalid_AndWritesNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));
        var body = AgentRunBody(manifestId, "nightly");
        body["ref"]!["is_fork"] = null;

        var answer = await CreateAgentRunAsync(world, body);

        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("request_invalid");
        var detail = answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Single(item => item.GetProperty("path").GetString() == "/ref/is_fork");
        detail.GetProperty("reason").GetString().ShouldBe("invalid_value");
        await AssertNoRunJobSpecJobSlotOrUsageAsync(world);
    }

    [Fact]
    public async Task AgentRun_WithExplicitIsForkFalse_IsCreated()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        await CreatePoolAsync(world, "nightly", AgentPoolTests.Profile(world.Project));

        var created = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "nightly"));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        (await JobCountAsync(world)).ShouldBe(1);
        (await SpecCountAsync(world)).ShouldBe(1);
        (await ScalarAsync<string>(world, $"select is_fork::text from public.run where org_id = '{world.Org:D}'")).ShouldBe("false");
    }

    [Fact]
    public async Task RunWithoutAgentOrIsFork_IsCreatedAndStoresFalse()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);

        var created = await RunCreationTests.CreateRunAsync(world, RunCreationTests.RunBody(manifestId));

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        (await ScalarAsync<string>(world, $"select is_fork::text from public.run where org_id = '{world.Org:D}' and id = '{runId:D}'")).ShouldBe("false");
        var read = await world.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}", world.Admin);
        read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        read.Body.GetProperty("agent_pool").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null);
        (await JobCountAsync(world)).ShouldBe(0);
        (await SpecCountAsync(world)).ShouldBe(0);
    }

    [Fact]
    public async Task RunWithoutAgent_RefWithoutIsFork_IsCreatedAndStoresFalse()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var body = new JsonObject
        {
            ["manifest_id"] = manifestId.ToString("D"),
            ["ref"] = new JsonObject
            {
                ["kind"] = "branch",
                ["name"] = "main",
                ["head_sha"] = JobSpecSamples.Commit,
            },
        };

        var created = await CreateAgentRunAsync(world, body);

        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        (await ScalarAsync<string>(
            world,
            $"select is_fork::text from public.run where org_id = '{world.Org:D}' and id = '{runId:D}'")).ShouldBe("false");
        (await JobCountAsync(world)).ShouldBe(0);
        (await SpecCountAsync(world)).ShouldBe(0);
    }

    private async Task AssertNoRunJobSpecJobSlotOrUsageAsync(World world)
    {
        await AssertNoAgentRowsAsync(world);
        (await ScalarAsync<long>(world, $"select count(*) from public.producer_slot where org_id = '{world.Org:D}'")).ShouldBe(0);
        (await ScalarAsync<long>(world, $"select count(*) from public.usage_ledger_entry where org_id = '{world.Org:D}'")).ShouldBe(0);
    }
}
