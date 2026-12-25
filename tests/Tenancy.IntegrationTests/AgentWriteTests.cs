using System.Net;
using System.Security.Cryptography;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// An agent sends evidence only for a job of the run whose lease its identity holds or held, and only while that
/// lease is live for complete/finalize/upload-url (05.7.2-T1.4 / AC6 and 05.10.1-T2 job half). Every case goes
/// through the real HTTP routes with a real agent token, a seeded job and a recording object store.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentWriteTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private const string ZipType = "application/zip";

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly TenancyHostPool _hosts = hosts;

    /// <summary>An execution key: 64 lowercase hex characters.</summary>
    private static string ExecutionKey(char fill) => new(fill, 64);

    /// <summary>A zip-signature body of 1024 bytes, the trace kind's accepted media type.</summary>
    private static byte[] TraceBody()
    {
        var body = new byte[1024];
        body[0] = 0x50;
        body[1] = 0x4B;
        body[2] = 0x03;
        body[3] = 0x04;
        body.AsSpan(4).Fill((byte)'A');
        return body;
    }

    private static object UploadBody(
        Guid runId, string producerId, string executionKey, int attemptNo, byte[] body) =>
        new
        {
            run_id = runId,
            producer_id = producerId,
            execution_key = executionKey,
            attempt_no = attemptNo,
            kind = "trace",
            media_type = ZipType,
            bytes = body.LongLength,
            sha256 = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(body)),
        };

    private static Task<ApiAnswer> UploadUrlAsAsync(
        JobLeaseWorld world, LeaseAgent agent, object body, string? idempotencyKey = null) =>
        world.Client.SendAsync(
            HttpMethod.Post, "/v1/artifacts/upload-url", JobLeaseWorld.As(agent), body, idempotencyKey ?? NewKey());

    private static Task<ApiAnswer> CompleteAsAsync(
        JobLeaseWorld world, LeaseAgent agent, Guid artifactId, string? idempotencyKey = null) =>
        world.Client.SendAsync(
            HttpMethod.Post, $"/v1/artifacts/{artifactId:D}/complete", JobLeaseWorld.As(agent), null,
            idempotencyKey ?? NewKey());

    private static Task<ApiAnswer> FinalizeAsAsync(
        JobLeaseWorld world,
        LeaseAgent agent,
        Guid runId,
        string producerId,
        int shard,
        string manifestHash,
        string? idempotencyKey = null) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            JobLeaseWorld.As(agent),
            new
            {
                producer_id = producerId,
                shard,
                last_sequence = 0,
                count = 0,
                manifest_hash = manifestHash,
            },
            idempotencyKey ?? NewKey());

    [Fact]
    public async Task Claimed_job_lets_its_holder_upload_complete_finalize_and_report_finished()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('a');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);

        var held = await world.ClaimHeldAsync(agent, run, job.JobId);
        var body = TraceBody();
        var uploaded = await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 1, body));
        uploaded.Status.ShouldBe(HttpStatusCode.OK, uploaded.ErrorMessage);
        var artifactId = uploaded.Body.GetProperty("artifact_id").GetGuid();
        var stagingKey = uploaded.Body.GetProperty("object_key").GetString()!;
        stagingKey.ShouldBe($"pending/{world.Org:D}/{artifactId:D}");
        storage.Put(stagingKey, body);

        var completed = await CompleteAsAsync(world, agent, artifactId);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        (await world.ArtifactStateAsync(artifactId)).ShouldBe("ready");
        storage.Copies.ShouldBe(1);

        var finalized = await FinalizeAsAsync(
            world, agent, run, job.ProducerId, job.ShardIndex, await world.ManifestHashAsync(run));
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeTrue();

        var beat = await world.HeartbeatAsync(agent, held.JobId, held.LeaseId, held.Epoch, "finished");
        beat.Status.ShouldBe(HttpStatusCode.OK, beat.ErrorMessage);
        (await world.JobAsync(held.JobId)).State.ShouldBe("finished");
    }

    [Fact]
    public async Task Expired_unreclaimed_lease_answers_409_stale_lease_on_every_agent_write()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('b');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);

        var held = await world.ClaimHeldAsync(agent, run, job.JobId);
        var body = TraceBody();
        var uploaded = await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 1, body));
        uploaded.Status.ShouldBe(HttpStatusCode.OK, uploaded.ErrorMessage);
        var artifactId = uploaded.Body.GetProperty("artifact_id").GetGuid();
        storage.Put(uploaded.Body.GetProperty("object_key").GetString()!, body);

        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.FromSeconds(-5));

        var manifestHash = await world.ManifestHashAsync(run);
        var artifactsBefore = await world.ArtifactCountAsync(run);
        var presignsBefore = storage.Presigns;
        var outboxBefore = await world.OutboxTasksAsync();
        var runStateBefore = await world.RunStateAsync(run);
        var runVersionBefore = await world.RunVersionAsync(run);

        var finalized = await FinalizeAsAsync(world, agent, run, job.ProducerId, job.ShardIndex, manifestHash);
        finalized.Status.ShouldBe(HttpStatusCode.Conflict, finalized.ErrorMessage);
        finalized.ErrorCode.ShouldBe("stale_lease");
        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeFalse();
        (await world.RunStateAsync(run)).ShouldBe(runStateBefore);
        (await world.RunVersionAsync(run)).ShouldBe(runVersionBefore);
        (await world.OutboxTasksAsync()).ShouldBe(outboxBefore);

        var secondUpload = await UploadUrlAsAsync(
            world, agent, UploadBody(run, job.ProducerId, executionKey, 2, body));
        secondUpload.Status.ShouldBe(HttpStatusCode.Conflict, secondUpload.ErrorMessage);
        secondUpload.ErrorCode.ShouldBe("stale_lease");
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        storage.Presigns.ShouldBe(presignsBefore);

        var completed = await CompleteAsAsync(world, agent, artifactId);
        completed.Status.ShouldBe(HttpStatusCode.Conflict, completed.ErrorMessage);
        completed.ErrorCode.ShouldBe("stale_lease");
        (await world.ArtifactStateAsync(artifactId)).ShouldBe("pending_upload");
        storage.Copies.ShouldBe(0);
    }

    [Fact]
    public async Task Reclaiming_an_expired_job_moves_the_write_to_the_new_holder_and_refuses_the_old_one()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agentA = await world.SeedAgentAsync(pool);
        var agentB = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var keyA = ExecutionKey('c');
        var keyB = ExecutionKey('d');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, keyA, job.ProducerId);
        await world.PlanKeyAsync(run, keyB, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);

        var heldA = await world.ClaimHeldAsync(agentA, run, job.JobId);
        var body = TraceBody();
        var mintedA = await UploadUrlAsAsync(world, agentA, UploadBody(run, job.ProducerId, keyA, 1, body));
        mintedA.Status.ShouldBe(HttpStatusCode.OK, mintedA.ErrorMessage);
        var artifactA = mintedA.Body.GetProperty("artifact_id").GetGuid();

        await world.SetLeaseEndAsync(heldA.LeaseId, TimeSpan.FromSeconds(-5));
        var heldB = await world.ClaimHeldAsync(agentB, run, job.JobId);
        heldB.Epoch.ShouldBeGreaterThan(heldA.Epoch);
        heldB.LeaseId.ShouldNotBe(heldA.LeaseId);

        var manifestHash = await world.ManifestHashAsync(run);
        var artifactsBefore = await world.ArtifactCountAsync(run);
        var outboxBefore = await world.OutboxTasksAsync();

        ApiAnswer[] stale =
        [
            await FinalizeAsAsync(world, agentA, run, job.ProducerId, job.ShardIndex, manifestHash),
            await UploadUrlAsAsync(world, agentA, UploadBody(run, job.ProducerId, keyB, 1, body)),
            await CompleteAsAsync(world, agentA, artifactA),
        ];
        ShouldAllBeStaleLease(stale);

        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeFalse();
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        (await world.OutboxTasksAsync()).ShouldBe(outboxBefore);
        (await world.ArtifactStateAsync(artifactA)).ShouldBe("pending_upload");
        storage.Copies.ShouldBe(0);

        var mintedB = await UploadUrlAsAsync(world, agentB, UploadBody(run, job.ProducerId, keyB, 1, body));
        mintedB.Status.ShouldBe(HttpStatusCode.OK, mintedB.ErrorMessage);
        var artifactB = mintedB.Body.GetProperty("artifact_id").GetGuid();
        artifactB.ShouldNotBe(artifactA);
        storage.Put(mintedB.Body.GetProperty("object_key").GetString()!, body);

        var completedB = await CompleteAsAsync(world, agentB, artifactB);
        completedB.Status.ShouldBe(HttpStatusCode.OK, completedB.ErrorMessage);
        (await world.ArtifactStateAsync(artifactB)).ShouldBe("ready");
        (await world.ArtifactStateAsync(artifactA)).ShouldBe("pending_upload");

        var finalizedB = await FinalizeAsAsync(world, agentB, run, job.ProducerId, job.ShardIndex, manifestHash);
        finalizedB.Status.ShouldBe(HttpStatusCode.Accepted, finalizedB.ErrorMessage);
        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeTrue();
    }

    [Fact]
    public async Task Unknown_unheld_foreign_pool_other_org_and_other_run_jobs_share_the_one_404()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var holder = await world.SeedAgentAsync(pool);
        var idle = await world.SeedAgentAsync(pool);
        var otherPool = await world.SeedPoolAsync();
        var otherPoolAgent = await world.SeedAgentAsync(otherPool);
        var foreignPool = await world.SeedPoolAsync(world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);

        var executionKey = ExecutionKey('e');
        var (run, job) = await SeedHeldRunAsync(world, pool, holder, executionKey);
        var body = TraceBody();
        var minted = await UploadUrlAsAsync(
            world, holder, UploadBody(run, job.ProducerId, executionKey, 1, body));
        minted.Status.ShouldBe(HttpStatusCode.OK, minted.ErrorMessage);
        var artifactId = minted.Body.GetProperty("artifact_id").GetGuid();
        storage.Put(minted.Body.GetProperty("object_key").GetString()!, body);

        // A second run with its own job, planned key and holder keeps "a job of another run" real.
        var otherAgent = await world.SeedAgentAsync(pool);
        var (otherRun, _) = await SeedHeldRunAsync(world, pool, otherAgent, ExecutionKey('f'));

        var manifestHash = await world.ManifestHashAsync(run);
        var artifactsBefore = await world.ArtifactCountAsync(run);
        var presignsBefore = storage.Presigns;

        var refusals = new List<ApiAnswer>();
        var cases = new (LeaseAgent Agent, Guid RunId)[]
        {
            (idle, run),
            (otherPoolAgent, run),
            (foreignAgent, run),
            (holder, otherRun),
            (holder, Guid.CreateVersion7()),
            (otherAgent, run),
        };
        foreach (var (agent, targetRun) in cases)
        {
            refusals.Add(await FinalizeAsAsync(world, agent, targetRun, job.ProducerId, 1, manifestHash));
            refusals.Add(await UploadUrlAsAsync(
                world, agent, UploadBody(targetRun, job.ProducerId, executionKey, 1, body)));
        }

        foreach (var agent in new[] { idle, otherPoolAgent, foreignAgent, otherAgent })
        {
            refusals.Add(await CompleteAsAsync(world, agent, artifactId));
        }

        refusals.Add(await CompleteAsAsync(world, holder, Guid.CreateVersion7()));

        ShouldAllBeTheOneNotFound(refusals);
        (await world.ArtifactStateAsync(artifactId)).ShouldBe("pending_upload");
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        storage.Presigns.ShouldBe(presignsBefore);
        storage.Copies.ShouldBe(0);
    }

    private static async Task<(Guid Run, AgentJobSeed Job)> SeedHeldRunAsync(
        JobLeaseWorld world, Guid pool, LeaseAgent holder, string executionKey)
    {
        var run = await world.SeedRunAsync();
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);
        await world.ClaimHeldAsync(holder, run, job.JobId);
        return (run, job);
    }

    private static void ShouldAllBeStaleLease(IEnumerable<ApiAnswer> answers)
    {
        foreach (var refused in answers)
        {
            refused.Status.ShouldBe(HttpStatusCode.Conflict, refused.ErrorMessage);
            refused.ErrorCode.ShouldBe("stale_lease");
        }
    }

    private static void ShouldAllBeTheOneNotFound(List<ApiAnswer> refusals)
    {
        var expected = JobLeaseWorld.RefusalOf(refusals[0]);
        refusals.ForEach(answer =>
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
            JobLeaseWorld.RefusalOf(answer).ShouldBe(expected);
        });
        refusals[0].ErrorCode.ShouldBe("not_found");
    }

    [Fact]
    public async Task Raw_report_upload_by_the_lease_holder_is_403_and_mints_nothing()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var executionKey = ExecutionKey('8');
        var (run, job) = await SeedHeldRunAsync(world, pool, agent, executionKey);
        var artifactsBefore = await world.ArtifactCountAsync(run);
        var presignsBefore = storage.Presigns;

        var refused = await UploadUrlAsAsync(world, agent, new
        {
            run_id = run,
            producer_id = job.ProducerId,
            execution_key = executionKey,
            attempt_no = 1,
            kind = "raw_report",
            media_type = "application/xml",
            bytes = 12,
            sha256 = "sha256:" + new string('a', 64),
        });

        refused.Status.ShouldBe(HttpStatusCode.Forbidden, refused.ErrorMessage);
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        storage.Presigns.ShouldBe(presignsBefore);
    }

    [Fact]
    public async Task Execution_key_planned_in_another_shard_is_422_and_mints_nothing()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('9');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, "shard-99");
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);
        await world.ClaimHeldAsync(agent, run, job.JobId);

        var artifactsBefore = await world.ArtifactCountAsync(run);
        var presignsBefore = storage.Presigns;

        var refused = await UploadUrlAsAsync(
            world, agent, UploadBody(run, job.ProducerId, executionKey, 1, TraceBody()));

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("unknown_execution_key");
        var detail = refused.Body.GetProperty("error").GetProperty("details")[0];
        detail.GetProperty("path").GetString().ShouldBe("/execution_key");
        detail.GetProperty("reason").GetString().ShouldBe("execution_key_other_shard");
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        storage.Presigns.ShouldBe(presignsBefore);
    }
}
