using System.Net;
using System.Security.Cryptography;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A lease claimed before a key rotation stays with the old identity: inside the overlap that identity still beats and
/// finishes the job, once the overlap ends it is refused as expired, and the successor never holds the lease.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AgentKeyRotationLeaseTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;
    private readonly TenancyHostPool _hosts = hosts;

    [Fact]
    public async Task InsideTheOverlap_OldIdentityBeatsAndFinishesItsLease_AndTheSuccessorIsRefusedOnIt()
    {
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        var held = await world.HoldAsync();
        var successor = await RotateAsync(world, held.Agent, overlapMinutes: 60);

        var beforeSuccessor = await world.SnapshotAsync(held.JobId);
        var refused = await world.HeartbeatAsync(successor, held.JobId, held.LeaseId, held.Epoch);
        refused.Status.ShouldBe(HttpStatusCode.Conflict, refused.ErrorMessage);
        refused.ErrorCode.ShouldBe("stale_lease");
        var refusedFinish = await world.HeartbeatAsync(successor, held.JobId, held.LeaseId, held.Epoch, "finished");
        refusedFinish.Status.ShouldBe(HttpStatusCode.Conflict, refusedFinish.ErrorMessage);
        refusedFinish.ErrorCode.ShouldBe("stale_lease");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(beforeSuccessor);

        var running = await world.BeatAsync(held, "running");
        running.Status.ShouldBe(HttpStatusCode.OK, running.ErrorMessage);
        var finished = await world.BeatAsync(held, "finished");
        finished.Status.ShouldBe(HttpStatusCode.OK, finished.ErrorMessage);
        (await world.JobAsync(held.JobId)).State.ShouldBe("finished");
        var lease = (await world.LeasesAsync(held.JobId)).Single();
        lease.Outcome.ShouldBe("completed");
        lease.IdentityId.ShouldBe(held.Agent.IdentityId, "the lease stays with the identity that claimed it");
    }

    [Fact]
    public async Task AfterTheOverlap_OldIdentityIsRefusedAsExpired_AndTheLeaseIsLeftUntouched()
    {
        await using var world = await JobLeaseWorld.StartAsync(_fixture, _hosts);
        var held = await world.HoldAsync();
        (await world.BeatAsync(held)).Status.ShouldBe(HttpStatusCode.OK, "positive control: the old identity beats before the rotation");
        var successor = await RotateAsync(world, held.Agent, overlapMinutes: 0);
        var before = await world.SnapshotAsync(held.JobId);

        foreach (var status in new string?[] { null, "running", "finished" })
        {
            var beat = await world.BeatAsync(held, status);
            beat.Status.ShouldBe(HttpStatusCode.Unauthorized, beat.ErrorMessage);
            beat.ErrorCode.ShouldBe("identity_expired", status);
        }

        var claim = await world.ClaimAsync(held.Agent);
        claim.Status.ShouldBe(HttpStatusCode.Unauthorized, claim.ErrorMessage);
        claim.ErrorCode.ShouldBe("identity_expired");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);

        var successorBeat = await world.HeartbeatAsync(successor, held.JobId, held.LeaseId, held.Epoch);
        successorBeat.Status.ShouldBe(HttpStatusCode.Conflict, successorBeat.ErrorMessage);
        successorBeat.ErrorCode.ShouldBe("stale_lease");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
    }

    /// <summary>Rotates <paramref name="agent"/> through the member route and enrols a token for the successor.</summary>
    private static async Task<LeaseAgent> RotateAsync(JobLeaseWorld world, LeaseAgent agent, int overlapMinutes)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/service-identities/{agent.IdentityId:D}/rotate",
            TenancyApiFactory.Resolved(user: world.Admin, orgHeader: world.Org),
            new { overlap_minutes = overlapMinutes },
            "rotate-" + Guid.CreateVersion7().ToString("N"));
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var successorId = answer.Id();
        answer.Id("rotated_from_id").ShouldBe(agent.IdentityId);

        var key = ECDsa.Create();
        key.ImportFromPem(answer.Body.GetProperty("bundle").GetProperty("private_key").GetString()!);
        var exchanged = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/agents/token", _ => { }, new { assertion = JobLeaseWorld.SignAssertion(key, successorId) });
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);

        return new LeaseAgent(successorId, agent.PoolId, key, exchanged.Text("token")!);
    }
}
