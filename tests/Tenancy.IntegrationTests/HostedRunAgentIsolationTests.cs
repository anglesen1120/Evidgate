using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance row 4: no agent can touch a hosted job. A same-organization agent with a matching pool claims
/// nothing while its cap is free, and heartbeat, events, artifact upload and finalize for the hosted job or run
/// are refused with the job row unchanged.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunAgentIsolationTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task HostedJob_WithAFreeAgentPool_IsNeverClaimed_AndAgentRoutesRefuseIt()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        await using var ciApi = TenancyApiFactory.Ci(
            fixture.AppConnectionString(hosted.Database), HostedRunWorld.Admitted());
        using var ci = ciApi.CreateClient();
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var hostedJob = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}' and run_id = '{runId:D}'");
        var pool = await SeedPoolAsync(hosted);
        var agent = await EnrolAsync(hosted, ci, pool);

        var firstClaim = await ClaimAsync(ci, agent);
        firstClaim.Status.ShouldBe(HttpStatusCode.OK, firstClaim.Body.GetRawText());
        JobIsNull(firstClaim.Body).ShouldBeTrue("the hosted job must not be claimable by an agent");
        await AssertAgentRoutesRefuseAsync(hosted, ci, agent, hostedJob, runId);
        await AssertHostedJobUnchangedAsync(hosted, hostedJob);

        var agentJob = await CreateAgentRunJobAsync(hosted, pool);
        var secondClaim = await ClaimAsync(ci, agent);
        secondClaim.Status.ShouldBe(HttpStatusCode.OK, secondClaim.Body.GetRawText());
        secondClaim.Body.GetProperty("job").GetProperty("job_id").GetGuid().ShouldBe(agentJob);
    }

    [Fact]
    public async Task HostedRun_AgentTokenBearer_Is403Forbidden_AndWritesNothing()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        await using var ciApi = TenancyApiFactory.Ci(
            fixture.AppConnectionString(hosted.Database), HostedRunWorld.Admitted());
        using var ci = ciApi.CreateClient();
        var pool = await SeedPoolAsync(hosted);
        var agent = await EnrolAsync(hosted, ci, pool);

        var answer = await ci.SendAsync(
            HttpMethod.Post, $"/v1/projects/{hosted.Project:D}/hosted-runs",
            JobLeaseWorld.As(agent), hosted.Body(), NewKey());

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body.GetRawText());
        answer.ErrorCode.ShouldBe("permission_denied");
        await hosted.AssertWroteNothingAsync();
        var control = await hosted.CreateAsync();
        control.Status.ShouldBe(HttpStatusCode.Created, control.ErrorMessage);
    }

    private static async Task AssertAgentRoutesRefuseAsync(
        HostedRunWorld hosted, HttpClient ci, LeaseAgent agent, Guid hostedJob, Guid runId)
    {
        var bearer = JobLeaseWorld.As(agent);
        var heartbeat = await ci.SendAsync(
            HttpMethod.Post, $"/v1/jobs/{hostedJob:D}/heartbeat", bearer,
            new { lease_id = Guid.CreateVersion7(), epoch = 1, status = "running" });
        await AssertRefusedAsync(heartbeat, "heartbeat");

        var executionKey = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select execution_key from public.planned_execution where run_id = '{runId:D}' limit 1");
        var events = await ci.SendAsync(
            HttpMethod.Post, $"/v1/runs/{runId:D}/events", bearer,
            new
            {
                schema_version = 1,
                events = new[]
                {
                    JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), executionKey, 1, hostedJob, 0, "shard-1"),
                },
            });
        await AssertRefusedAsync(events, "events");

        var upload = await ci.SendAsync(
            HttpMethod.Post, "/v1/artifacts/upload-url", bearer,
            new
            {
                run_id = runId,
                producer_id = "shard-1",
                execution_key = executionKey,
                attempt_no = 1,
                kind = "trace",
                media_type = "application/zip",
                bytes = 128,
                sha256 = "sha256:" + new string('7', 64),
            },
            NewKey());
        await AssertRefusedAsync(upload, "upload-url");

        var manifestHash = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select job_spec_hash from public.job where id = '{hostedJob:D}'");
        var finalize = await ci.SendAsync(
            HttpMethod.Post, $"/v1/runs/{runId:D}/finalize", bearer,
            new { producer_id = "shard-1", shard = 1, last_sequence = 0, count = 0, manifest_hash = manifestHash },
            NewKey());
        await AssertRefusedAsync(finalize, "finalize");
    }

    private static async Task AssertRefusedAsync(ApiAnswer answer, string route)
    {
        answer.Status.ShouldBe(HttpStatusCode.NotFound, $"{route}: {answer.Body.GetRawText()}");
        answer.ErrorCode.ShouldBe("not_found", route);
    }

    private static async Task AssertHostedJobUnchangedAsync(HostedRunWorld hosted, Guid hostedJob)
    {
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select state || '|' || epoch || '|' || version || '|' || coalesce(pool_id::text, 'null') "
            + $"from public.job where id = '{hostedJob:D}'"))
            .ShouldBe("queued|0|1|null");
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.job_lease where job_id = '{hostedJob:D}'")).ShouldBe(0);
    }

    private static bool JobIsNull(JsonElement body) =>
        !body.TryGetProperty("job", out var job) || job.ValueKind == JsonValueKind.Null;

    private static Task<ApiAnswer> ClaimAsync(HttpClient ci, LeaseAgent agent) =>
        ci.SendAsync(
            HttpMethod.Post, "/v1/agents/jobs/claim", JobLeaseWorld.As(agent), body: null, NewKey());

    private static async Task<Guid> SeedPoolAsync(HostedRunWorld hosted)
    {
        var pool = Guid.CreateVersion7();
        var profile = Evidgate.Modules.Orchestrator.Domain.JobSpecCodec.Write(JobLeaseWorld.Profile("1.55.0"));
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"""
             insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability, execution_profile, state)
             values ('{pool:D}', '{hosted.Org:D}', 'hosted-probe-{pool.ToString("N")[20..]}', 1,
                     '{JobLeaseWorld.CapabilityJson("1.55.0")}'::jsonb, '{profile}'::jsonb, 'active');
             insert into public.agent_pool_project (id, org_id, pool_id, project_id)
             values (gen_random_uuid(), '{hosted.Org:D}', '{pool:D}', '{hosted.Project:D}');
             """);
        return pool;
    }

    private static async Task<LeaseAgent> EnrolAsync(HostedRunWorld hosted, HttpClient ci, Guid pool)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = Guid.CreateVersion7();
        var membership = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database,
            $"select id from public.membership where org_id = '{hosted.Org:D}' and user_id = '{hosted.World.User:D}' limit 1");
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"""
             insert into public.service_identity (id, org_id, pool_id, name, public_key, expires_at, created_by)
             values ('{id:D}', '{hosted.Org:D}', '{pool:D}', 'agent-{id.ToString("N")[20..]}',
                     '\x{Convert.ToHexString(key.ExportSubjectPublicKeyInfo())}', now() + interval '30 days', '{membership:D}')
             """);
        var answer = await ci.SendAsync(
            HttpMethod.Post, "/v1/agents/token", _ => { },
            new { assertion = JobLeaseWorld.SignAssertion(key, id) });
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        return new LeaseAgent(id, pool, key, answer.Body.GetProperty("token").GetString()!);
    }

    // The positive control is an ordinary agent run of the same pool: its own run, slot, version 1 document and job.
    private static async Task<Guid> CreateAgentRunJobAsync(HostedRunWorld hosted, Guid pool)
    {
        var poolKey = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select pool_key from public.agent_pool where id = '{pool:D}'");
        var run = await hosted.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{hosted.Project:D}/runs",
            hosted.Admin,
            new
            {
                manifest_id = hosted.ManifestId,
                @ref = new { kind = "branch", name = "main", head_sha = JobSpecSamples.Commit, is_fork = false },
                components = new { api = JobSpecSamples.AppDigest },
                agent = new { pool_key = poolKey },
            },
            NewKey());
        run.Status.ShouldBe(HttpStatusCode.Created, run.ErrorMessage);

        return await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}' and run_id = '{run.Id("run_id"):D}'");
    }
}
