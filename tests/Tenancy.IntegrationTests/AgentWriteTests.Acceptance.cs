using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Agent writes through the real host and PostgreSQL at the expiry boundary, across the routes opened to agents
/// when the caller never held the job or belongs to another organization, and after revocation.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AgentWriteTests
{
    [Fact]
    public async Task LeaseAtExpiry_AgentFinalizeUploadAndComplete_RefusedStaleLeaseUntilReclaimed()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('a');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);
        var held = await world.ClaimHeldAsync(agent, run, job.JobId);
        var body = TraceBody();
        var first = await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 1, body));
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var firstId = first.Body.GetProperty("artifact_id").GetGuid();
        storage.Put(first.Body.GetProperty("object_key").GetString()!, body);
        var completed = await CompleteAsAsync(world, agent, firstId);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        var secondUpload = await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 2, body));
        secondUpload.Status.ShouldBe(HttpStatusCode.OK, secondUpload.ErrorMessage);
        var pendingId = secondUpload.Body.GetProperty("artifact_id").GetGuid();
        var artifactsBefore = await world.ArtifactCountAsync(run);

        await world.SetLeaseEndAsync(held.LeaseId, TimeSpan.Zero);
        var manifestHash = await world.ManifestHashAsync(run);
        var finalized = await FinalizeDeclaredAsync(world, agent, run, job.ProducerId, job.ShardIndex, 0, 0, manifestHash);
        finalized.Status.ShouldBe(HttpStatusCode.Conflict, finalized.ErrorMessage);
        finalized.ErrorCode.ShouldBe("stale_lease");
        var upload = await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 3, body));
        upload.Status.ShouldBe(HttpStatusCode.Conflict, upload.ErrorMessage);
        upload.ErrorCode.ShouldBe("stale_lease");
        var complete = await CompleteAsAsync(world, agent, pendingId);
        complete.Status.ShouldBe(HttpStatusCode.Conflict, complete.ErrorMessage);
        complete.ErrorCode.ShouldBe("stale_lease");
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        (await world.ArtifactStateAsync(pendingId)).ShouldBe("pending_upload");
        storage.Copies.ShouldBe(1);
        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeFalse();

        var reclaimed = await world.ClaimHeldAsync(second, run, job.JobId);
        reclaimed.Epoch.ShouldBe(held.Epoch + 1);
        var byNewHolder = await FinalizeDeclaredAsync(
            world, second, run, job.ProducerId, job.ShardIndex, 0, 0, manifestHash);
        byNewHolder.Status.ShouldBe(HttpStatusCode.Accepted, byNewHolder.ErrorMessage);
        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeTrue();
    }

    [Fact]
    public async Task UnknownAndForeignOrgAgents_AllFourOpenedRoutes_ShareTheOne404Body()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var holder = await world.SeedAgentAsync(pool);
        var idle = await world.SeedAgentAsync(pool);
        var foreign = await world.SeedAgentAsync(await world.SeedPoolAsync(world.ForeignOrg));
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('f');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);
        var held = await world.ClaimHeldAsync(holder, run, job.JobId);
        var body = TraceBody();
        var live = await world.PostAgentEventsAsync(
            holder,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), executionKey, 1, job.JobId, held.Epoch, job.ProducerId));
        live.Status.ShouldBe(HttpStatusCode.OK, live.ErrorMessage);
        var pending = await UploadUrlAsAsync(world, holder, UploadBody(run, job.ProducerId, executionKey, 1, body));
        pending.Status.ShouldBe(HttpStatusCode.OK, pending.ErrorMessage);
        var pendingId = pending.Body.GetProperty("artifact_id").GetGuid();
        var ready = await UploadUrlAsAsync(world, holder, UploadBody(run, job.ProducerId, executionKey, 2, body));
        ready.Status.ShouldBe(HttpStatusCode.OK, ready.ErrorMessage);
        storage.Put(ready.Body.GetProperty("object_key").GetString()!, body);
        (await CompleteAsAsync(world, holder, ready.Body.GetProperty("artifact_id").GetGuid()))
            .Status.ShouldBe(HttpStatusCode.OK);
        var manifestHash = await world.ManifestHashAsync(run);
        var finalized = await FinalizeDeclaredAsync(world, holder, run, job.ProducerId, job.ShardIndex, 1, 1, manifestHash);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        var artifactsBefore = await world.ArtifactCountAsync(run);
        var presignsBefore = storage.Presigns;

        var refusals = new List<ApiAnswer>();
        foreach (var caller in new[] { idle, foreign })
        {
            refusals.AddRange(await AttemptOpenedRoutesAsync(
                world, caller, run, job, executionKey, held.Epoch, manifestHash, pendingId, body));
        }

        var expected = JobLeaseWorld.RefusalOf(refusals[0]);
        refusals.ForEach(answer =>
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("not_found");
            JobLeaseWorld.RefusalOf(answer).ShouldBe(expected);
        });
        (await world.ArtifactCountAsync(run)).ShouldBe(artifactsBefore);
        (await world.ArtifactStateAsync(pendingId)).ShouldBe("pending_upload");
        storage.Presigns.ShouldBe(presignsBefore);
        storage.Copies.ShouldBe(1);
        (await world.ScalarAsync<long>($"select count(*) from public.event where run_id = '{run:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task RevokedAgentToken_OnEveryOpenedAgentRoute_Answers401IdentityRevoked()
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
        (await world.PostAgentEventsAsync(
            agent,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), executionKey, 1, job.JobId, held.Epoch, job.ProducerId)))
            .Status.ShouldBe(HttpStatusCode.OK);
        var minted = await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 1, body));
        minted.Status.ShouldBe(HttpStatusCode.OK, minted.ErrorMessage);
        var artifactId = minted.Body.GetProperty("artifact_id").GetGuid();
        storage.Put(minted.Body.GetProperty("object_key").GetString()!, body);
        (await CompleteAsAsync(world, agent, artifactId)).Status.ShouldBe(HttpStatusCode.OK);
        (await world.HeartbeatAsync(agent, job.JobId, held.LeaseId, held.Epoch, "running"))
            .Status.ShouldBe(HttpStatusCode.OK);

        await world.RevokeAsync(agent);
        var manifestHash = await world.ManifestHashAsync(run);
        ApiAnswer[] refusals =
        [
            await world.PostAgentEventsAsync(
                agent,
                run,
                JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), executionKey, 2, job.JobId, held.Epoch, job.ProducerId)),
            await world.ClaimAsync(agent),
            await world.HeartbeatAsync(agent, job.JobId, held.LeaseId, held.Epoch, "running"),
            await FinalizeDeclaredAsync(world, agent, run, job.ProducerId, job.ShardIndex, 1, 1, manifestHash),
            await UploadUrlAsAsync(world, agent, UploadBody(run, job.ProducerId, executionKey, 2, body)),
            await CompleteAsAsync(world, agent, artifactId),
        ];
        foreach (var answer in refusals)
        {
            answer.Status.ShouldBe(HttpStatusCode.Unauthorized, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("identity_revoked");
        }

        (await world.ScalarAsync<long>($"select count(*) from public.event where run_id = '{run:D}'")).ShouldBe(1);
        (await world.ArtifactCountAsync(run)).ShouldBe(1);
        (await world.SlotClosedAsync(run, job.ProducerId)).ShouldBeFalse();
        (await world.JobAsync(job.JobId)).State.ShouldBe("running");
        (await world.LeasesAsync(job.JobId)).ShouldHaveSingleItem().Outcome.ShouldBe("active");
    }

    private static async Task<List<ApiAnswer>> AttemptOpenedRoutesAsync(
        JobLeaseWorld world,
        LeaseAgent caller,
        Guid run,
        AgentJobSeed job,
        string executionKey,
        int epoch,
        string manifestHash,
        Guid artifactId,
        byte[] body)
    {
        var answers = new List<ApiAnswer>
        {
            await world.PostAgentEventsAsync(
                caller,
                run,
                JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), executionKey, 2, job.JobId, epoch, job.ProducerId)),
            await FinalizeDeclaredAsync(world, caller, run, job.ProducerId, job.ShardIndex, 1, 1, manifestHash),
            await UploadUrlAsAsync(world, caller, UploadBody(run, job.ProducerId, executionKey, 3, body)),
            await CompleteAsAsync(world, caller, artifactId),
        };
        return answers;
    }

    private static Task<ApiAnswer> FinalizeDeclaredAsync(
        JobLeaseWorld world,
        LeaseAgent agent,
        Guid runId,
        string producerId,
        int shardIndex,
        long lastSequence,
        int count,
        string manifestHash) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            JobLeaseWorld.As(agent),
            new
            {
                producer_id = producerId,
                shard = shardIndex,
                last_sequence = lastSequence,
                count = count,
                manifest_hash = manifestHash,
            },
            NewKey());
}
