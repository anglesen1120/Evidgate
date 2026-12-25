using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using World = Tenancy.IntegrationTests.RunCreationTests.World;

namespace Tenancy.IntegrationTests;

public sealed partial class AgentRunCreateTests
{
    [Fact]
    public async Task AgentRun_ClaimedExecutedAndFinalizedByAnAgent_EndsWithOneFinishedJob()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var manifestId = await UploadOneShardAsync(world);
        var profile = AgentPoolTests.Profile(world.Project);
        var poolId = await CreatePoolAsync(world, "nightly", profile);
        var created = await CreateAgentRunAsync(world, AgentRunBody(manifestId, "nightly"));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        await using var host = TenancyApiFactory.Ci(_fixture.AppConnectionString(world.Database));
        using var client = host.CreateClient();
        var agent = await EnrolAgentAsync(client, world, poolId);

        var claimed = await client.SendAsync(HttpMethod.Post, "/v1/agents/jobs/claim", agent, body: null, NewKey());
        claimed.Status.ShouldBe(HttpStatusCode.OK, claimed.ErrorMessage);
        var job = HeartbeatSteps.ClaimedJob(claimed).ShouldNotBeNull("the created job is handed out");
        var document = job.GetProperty("job_spec").GetRawText();
        document.ShouldBe(ExpectedJobSpec(world, runId, profile).Canonical);
        JobSpecCodec.Hash(Encoding.UTF8.GetBytes(document)).ShouldBe(
            await ScalarAsync<string>(world, $"select job_spec_hash from public.job where org_id = '{world.Org:D}'"));

        var jobId = job.GetProperty("job_id").GetGuid();
        var leaseId = job.GetProperty("lease_id").GetGuid();
        var epoch = job.GetProperty("epoch").GetInt32();
        var producer = job.GetProperty("producer_id").GetString()!;
        (await BeatAsync(client, agent, jobId, leaseId, epoch, "running")).Status.ShouldBe(HttpStatusCode.OK);

        var keys = await _fixture.ColumnAsync<string>(
            world.Database,
            $"select execution_key from public.planned_execution where run_id = '{runId:D}' order by execution_key");
        keys.ShouldNotBeEmpty();
        var events = keys.Select((key, index) =>
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, index + 1, jobId, epoch, producer)).ToArray();
        var sent = await client.SendAsync(
            HttpMethod.Post, $"/v1/runs/{runId:D}/events", agent, new { schema_version = 1, events });
        sent.Status.ShouldBe(HttpStatusCode.OK, sent.ErrorMessage);

        var finalized = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            agent,
            new
            {
                producer_id = producer,
                shard = job.GetProperty("shard").GetInt32(),
                last_sequence = (long)events.Length,
                count = events.Length,
                manifest_hash = job.GetProperty("manifest_hash").GetString(),
            },
            NewKey());
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        var done = await BeatAsync(client, agent, jobId, leaseId, epoch, "finished");
        done.Status.ShouldBe(HttpStatusCode.OK, done.ErrorMessage);

        (await JobCountAsync(world)).ShouldBe(1);
        (await ScalarAsync<string>(world, $"select state from public.job where org_id = '{world.Org:D}'")).ShouldBe("finished");
        (await ScalarAsync<long>(world, $"select count(*) from public.case_attempt where job_id = '{jobId:D}'"))
            .ShouldBe(events.Length);
        (await ScalarAsync<string>(world, $"select state from public.run where id = '{runId:D}'")).ShouldBe("collecting");
    }

    private static Task<ApiAnswer> BeatAsync(
        HttpClient client, Action<HttpRequestHeaders> agent, Guid jobId, Guid leaseId, int epoch, string status) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/jobs/{jobId:D}/heartbeat",
            agent,
            new { lease_id = leaseId, epoch, status });

    private async Task<Action<HttpRequestHeaders>> EnrolAgentAsync(HttpClient client, World world, Guid poolId)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var identity = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            $"""
             insert into public.service_identity (id, org_id, pool_id, name, public_key, expires_at, created_by)
             select '{identity}', '{world.Org:D}', '{poolId}', 'agent-end-to-end',
                    '\x{Convert.ToHexString(key.ExportSubjectPublicKeyInfo())}', now() + interval '1 day', m.id
               from public.membership m where m.org_id = '{world.Org:D}' and m.status = 'active' limit 1
             """);
        var exchanged = await client.SendAsync(
            HttpMethod.Post,
            "/v1/agents/token",
            _ => { },
            new { assertion = JobLeaseWorld.SignAssertion(key, identity) });
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.Body.GetRawText());
        var token = exchanged.Body.GetProperty("token").GetString()!;

        return headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }
}
