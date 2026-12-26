using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The hosted worker's whole chain over the real routes on PostgreSQL, judged beside a CI run that sends the same
/// evidence, and what admission and a cancel do to the worker.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedChainTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Theory]
    [InlineData("passed", true)]
    [InlineData("failed", false)]
    public async Task Chain_HostedRun_IsJudgedLikeACiRunWithTheSameEvidence(string status, bool passes)
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await HostedRunWorld.StartAsync(
            fixture,
            hosts,
            HostedChain.Configuration(),
            database,
            services: services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(storage);
            });
        await PinPolicyAsync(hosted);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;

        var held = await HostedChain.ClaimJobAsync(client, worker);
        held.RunId.ShouldBe(queued.RunId);
        held.JobId.ShouldBe(queued.JobId);
        ShouldAnswer(await HostedChain.HeartbeatAsync(client, held, "running"), HttpStatusCode.OK);
        var artifact = await HostedChain.UploadAsync(client, storage, held, queued.ExecutionKey);
        ShouldAnswer(await HostedChain.CompleteAsync(client, held, artifact), HttpStatusCode.OK);
        ShouldAnswer(
            await HostedChain.EventsAsync(client, held, HostedChain.Event(held, queued.ExecutionKey, status: status)),
            HttpStatusCode.OK);
        ShouldAnswer(await HostedChain.FinalizeAsync(client, held), HttpStatusCode.Accepted);
        var finished = await HostedChain.HeartbeatAsync(client, held, "finished");
        finished.Status.ShouldBe(HttpStatusCode.OK, finished.Body.GetRawText());
        finished.Text("state").ShouldBe("finished");

        var ciRun = await CiRunAsync(hosted, storage, held.ManifestHash, status);
        var hostedDecision = await JudgeAsync(hosted, queued.RunId);
        var ciDecision = await JudgeAsync(hosted, ciRun);

        hostedDecision.Decision.ShouldBe(ciDecision.Decision);
        hostedDecision.Reasons.ShouldBe(ciDecision.Reasons);
        (hostedDecision.Decision == "PASS").ShouldBe(passes, hostedDecision.Decision);
        (await EvidenceAsync(hosted, queued.RunId)).ShouldBe(await EvidenceAsync(hosted, ciRun));
    }

    [Fact]
    public async Task Claim_AdmissionOff_HandsOutNothing()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        await using var off = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database), TenancyApiFactory.Keys.Configuration);
        using var offClient = off.CreateClient();

        HostedChain.HeldOf(await HostedChain.ClaimAsync(offClient, worker)).ShouldBeNull();

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldContain("jobs=queued/0");
        (await hosted.Fixture.ScalarAsync<long>(hosted.Database, "select count(*) from public.job_lease")).ShouldBe(0);
        (await HostedChain.ClaimJobAsync(hosted.Client, worker)).JobId.ShouldBe(queued.JobId);
    }

    [Fact]
    public async Task Cancel_OfARunningHostedRun_ReachesTheNextHeartbeat_AndTheRunEndsCanceled()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker);
        ShouldAnswer(await HostedChain.HeartbeatAsync(hosted.Client, held, "running"), HttpStatusCode.OK);

        var canceled = await hosted.Client.SendAsync(
            HttpMethod.Post, $"/v1/runs/{queued.RunId:D}/cancel", hosted.Admin, new { reason = "stop" }, NewKey());
        canceled.Status.ShouldBe(HttpStatusCode.Accepted, canceled.Body.GetRawText());

        HostedChain.ShouldBeRefused(
            await HostedChain.HeartbeatAsync(hosted.Client, held),
            HttpStatusCode.Conflict,
            "job_finished",
            "heartbeat");
        HostedChain.ShouldBeRefused(
            await HostedChain.EventsAsync(hosted.Client, held, HostedChain.Event(held, queued.ExecutionKey)),
            HttpStatusCode.Conflict,
            "stale_lease",
            "events");
        var rows = await HostedChain.RunRowsAsync(hosted, queued.RunId);
        rows.ShouldContain("run=canceled");
        rows.ShouldContain("jobs=canceled/1");
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, worker)).ShouldBeNull();
    }

    private static void ShouldAnswer(ApiAnswer answer, HttpStatusCode status) =>
        answer.Status.ShouldBe(status, answer.Body.GetRawText());

    /// <summary>The project's active policy, which run creation pins.</summary>
    private static Task PinPolicyAsync(HostedRunWorld hosted)
    {
        var revision = Guid.CreateVersion7();
        return hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"""
             insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
             values ('{revision:D}', '{hosted.Org:D}', '{hosted.Project:D}', 1,
                     'sha256:{new string('d', 64)}', jsonb_build_object(), 'active', '{hosted.World.User:D}');
             insert into public.policy_activation (id, org_id, project_id, policy_revision_id, mode, activated_by)
             values ('{Guid.CreateVersion7():D}', '{hosted.Org:D}', '{hosted.Project:D}', '{revision:D}', 'advisory',
                     '{hosted.World.User:D}')
             """);
    }

    /// <summary>A CI run of the same manifest that uploads the same file and sends the same result.</summary>
    private static async Task<Guid> CiRunAsync(
        HostedRunWorld hosted, RecordingObjectStorage storage, string manifestHash, string status)
    {
        var (secret, _) = await IngestBearer.CreateTokenAsync(hosted.Client, hosted.Admin, hosted.Project, "twin");
        using var ci = await IngestBearer.BearerClientAsync(hosted.World.Api, hosted.Client, secret);
        var created = await ci.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{hosted.Project}/runs",
            _ => { },
            new { manifest_id = hosted.ManifestId, components = new { api = JobSpecSamples.AppDigest } },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.Body.GetRawText());
        var runId = created.Id("run_id");
        var executionKey = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select execution_key from public.planned_execution where run_id = '{runId:D}'");

        var trace = AgentWriteTests.TraceBody();
        var upload = await ci.SendAsync(
            HttpMethod.Post,
            "/v1/artifacts/upload-url",
            _ => { },
            AgentWriteTests.UploadBody(runId, "shard-1", executionKey, 1, trace),
            NewKey());
        upload.Status.ShouldBe(HttpStatusCode.OK, upload.Body.GetRawText());
        storage.Put(upload.Text("object_key")!, trace);
        ShouldAnswer(
            await ci.SendAsync(
                HttpMethod.Post, $"/v1/artifacts/{upload.Id("artifact_id"):D}/complete", _ => { }, null, NewKey()),
            HttpStatusCode.OK);

        var result = JobLeaseWorld.AgentEvent(
            Guid.CreateVersion7(), executionKey, 1, Guid.Empty, 0, "shard-1", status: status);
        result.Remove("job_id");
        result.Remove("epoch");
        ShouldAnswer(
            await ci.SendAsync(HttpMethod.Post, $"/v1/runs/{runId:D}/events", _ => { }, IngestEventBatchTests.Batch(result)),
            HttpStatusCode.OK);
        ShouldAnswer(
            await ci.SendAsync(
                HttpMethod.Post,
                $"/v1/runs/{runId:D}/finalize",
                _ => { },
                new { producer_id = "shard-1", shard = 1, last_sequence = 1, count = 1, manifest_hash = manifestHash },
                NewKey()),
            HttpStatusCode.Accepted);
        return runId;
    }

    private static async Task<(string Decision, string[] Reasons)> JudgeAsync(HostedRunWorld hosted, Guid runId)
    {
        var services = hosted.World.Api.Services;
        var revision = await SuiteCoverageProducerTests.ReconcileAsync(services, hosted.Org, runId);
        await SuiteCoverageProducerTests.EvaluateAsync(services, hosted.Org, runId, revision);
        var answer = await hosted.Client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}/decision", hosted.Admin);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        return (
            answer.Text("decision")!,
            [.. answer.Body.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()!)]);
    }

    private static Task<string> EvidenceAsync(HostedRunWorld hosted, Guid runId) =>
        hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"""
             select concat_ws(' ',
               (select string_agg(normalized_status, ',') from public.case_attempt where run_id = '{runId:D}'),
               (select string_agg(kind || '/' || state || '/' || bytes, ',') from public.artifact
                 where run_id = '{runId:D}'))
             """);
}
