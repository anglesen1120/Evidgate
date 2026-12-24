using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The heartbeat's and claim's refusals: a stale lease is one body whatever field is wrong, another pool or
/// organization sees the unknown-job 404 byte for byte, revoked and non-agent callers are refused before any
/// row changes, and a malformed body writes nothing.
/// </summary>
public sealed partial class JobHeartbeatTests
{
    private static async Task<string> RefusalEnvelopeAsync(
        JobLeaseWorld world,
        LeaseAgent agent,
        Guid jobId,
        Guid leaseId,
        int epoch,
        HttpStatusCode status,
        string code)
    {
        var answer = await world.HeartbeatAsync(agent, jobId, leaseId, epoch);
        answer.Status.ShouldBe(status, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(code);
        return CancelRunTestData.Envelope(answer);
    }

    [Fact]
    public async Task Heartbeat_StaleLeaseRefusals_AreIdentical409()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var firstHeld = await world.HoldAsync(first);
        await world.SetLeaseEndAsync(firstHeld.LeaseId, TimeSpan.FromSeconds(-1));
        var current = await world.ClaimNextAsync(second, firstHeld.Run, firstHeld.JobId);
        current.Epoch.ShouldBe(2);

        var before = await world.SnapshotAsync(current.JobId);
        var otherIdentity = await RefusalEnvelopeAsync(world, first, current.JobId, current.LeaseId, current.Epoch,
            HttpStatusCode.Conflict, "stale_lease");
        var wrongLease = await RefusalEnvelopeAsync(world, second, current.JobId, Guid.CreateVersion7(), current.Epoch,
            HttpStatusCode.Conflict, "stale_lease");
        var epochAhead = await RefusalEnvelopeAsync(world, second, current.JobId, current.LeaseId, current.Epoch + 1,
            HttpStatusCode.Conflict, "stale_lease");
        var epochBehind = await RefusalEnvelopeAsync(world, second, current.JobId, current.LeaseId, current.Epoch - 1,
            HttpStatusCode.Conflict, "stale_lease");

        new[] { otherIdentity, wrongLease, epochAhead, epochBehind }.Distinct().Count().ShouldBe(1,
            "a stale lease answers one body whatever the wrong field is");
        (await world.SnapshotAsync(current.JobId)).ShouldBeUnchangedFrom(before);
        (await world.BeatAsync(current)).Status.ShouldBe(HttpStatusCode.OK, "positive control: the current lease beats");
    }

    [Fact]
    public async Task Heartbeat_WithAnotherJobsLeaseId_Answers409StaleLease_AndChangesNothing()
    {
        await using var world = await StartAsync();
        var agent = await world.SeedAgentAsync(await world.SeedPoolAsync());
        var first = await world.HoldAsync(agent);
        var second = await world.HoldAsync(agent);
        var before = await world.SnapshotAsync(first.JobId);

        var answer = await world.HeartbeatAsync(agent, first.JobId, second.LeaseId, first.Epoch);

        answer.Status.ShouldBe(HttpStatusCode.Conflict, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe("stale_lease");
        (await world.SnapshotAsync(first.JobId)).ShouldBeUnchangedFrom(before);
        (await world.BeatAsync(second)).Status
            .ShouldBe(HttpStatusCode.OK, "positive control: the lease id on its own job beats");
    }

    [Fact]
    public async Task Heartbeat_OtherPoolOtherOrgAndUnknownJob_ShareOne404()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var otherPool = await world.SeedPoolAsync();
        var otherPoolAgent = await world.SeedAgentAsync(otherPool);
        var foreignPool = await world.SeedPoolAsync(org: world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);

        var before = await world.SnapshotAsync(held.JobId);
        var otherPoolAnswer = await RefusalEnvelopeAsync(world, otherPoolAgent, held.JobId, held.LeaseId, held.Epoch,
            HttpStatusCode.NotFound, "not_found");
        var foreignAnswer = await RefusalEnvelopeAsync(world, foreignAgent, held.JobId, held.LeaseId, held.Epoch,
            HttpStatusCode.NotFound, "not_found");
        var unknownAnswer = await RefusalEnvelopeAsync(world, held.Agent, Guid.CreateVersion7(), held.LeaseId,
            held.Epoch, HttpStatusCode.NotFound, "not_found");

        new[] { otherPoolAnswer, foreignAnswer, unknownAnswer }.Distinct().Count().ShouldBe(1);
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
        (await world.BeatAsync(held)).Status.ShouldBe(HttpStatusCode.OK, "positive control: the holder's heartbeat is accepted");
    }

    [Fact]
    public async Task Claim_FromAnotherPoolOrOrg_NeverReturnsAnotherPoolsJob()
    {
        await using var world = await StartAsync();
        var poolA = await world.SeedPoolAsync();
        var agentA = await world.SeedAgentAsync(poolA);
        var runA = await world.SeedRunAsync();
        var jobA = await world.SeedJobAsync(poolA, runId: runA);

        var poolB = await world.SeedPoolAsync();
        var agentB = await world.SeedAgentAsync(poolB);
        var foreignPool = await world.SeedPoolAsync(org: world.ForeignOrg);
        var foreignAgent = await world.SeedAgentAsync(foreignPool);

        var byPoolB = await world.ClaimAsync(agentB);
        byPoolB.Status.ShouldBe(HttpStatusCode.OK, byPoolB.ErrorMessage);
        HeartbeatSteps.ClaimedJob(byPoolB).HasValue.ShouldBeFalse();
        var byForeign = await world.ClaimAsync(foreignAgent);
        byForeign.Status.ShouldBe(HttpStatusCode.OK, byForeign.ErrorMessage);
        HeartbeatSteps.ClaimedJob(byForeign).HasValue.ShouldBeFalse();
        (await world.JobAsync(jobA)).State.ShouldBe("queued");
        (await world.LeasesAsync(jobA)).ShouldBeEmpty();

        var byPoolA = await world.ClaimAsync(agentA);
        byPoolA.Status.ShouldBe(HttpStatusCode.OK, byPoolA.ErrorMessage);
        var claimed = HeartbeatSteps.ClaimedJob(byPoolA);
        claimed.HasValue.ShouldBeTrue("pool A's own claim gets its job");
        claimed!.Value.GetProperty("job_id").GetGuid().ShouldBe(jobA);
    }

    [Fact]
    public async Task RevokedIdentity_NextClaimAndHeartbeat_401IdentityRevoked()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        (await world.BeatAsync(held)).Status.ShouldBe(HttpStatusCode.OK, "positive control: the agent beats before revocation");
        await world.RevokeAsync(held.Agent);
        var before = await world.SnapshotAsync(held.JobId);

        var claim = await world.ClaimAsync(held.Agent);
        claim.Status.ShouldBe(HttpStatusCode.Unauthorized, claim.ErrorMessage);
        claim.ErrorCode.ShouldBe("identity_revoked");

        var heartbeat = await world.BeatAsync(held);
        heartbeat.Status.ShouldBe(HttpStatusCode.Unauthorized, heartbeat.ErrorMessage);
        heartbeat.ErrorCode.ShouldBe("identity_revoked");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
    }

    [Fact]
    public async Task Heartbeat_InvalidBody_Is4xxAndChangesNothing()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        var lease = held.LeaseId.ToString("D");
        var epoch = held.Epoch.ToString(CultureInfo.InvariantCulture);
        var invalid = new (string Label, string Json, HttpStatusCode Expected)[]
        {
            ("not JSON", """{"lease_id":""", HttpStatusCode.BadRequest),
            ("missing lease_id", $$"""{"epoch":{{epoch}}}""", HttpStatusCode.UnprocessableEntity),
            ("missing epoch", $$"""{"lease_id":"{{lease}}"}""", HttpStatusCode.UnprocessableEntity),
            ("extra member", $$"""{"lease_id":"{{lease}}","epoch":{{epoch}},"extra":true}""",
                HttpStatusCode.UnprocessableEntity),
            ("status null", $$"""{"lease_id":"{{lease}}","epoch":{{epoch}},"status":null}""",
                HttpStatusCode.UnprocessableEntity),
            ("status unknown", $$"""{"lease_id":"{{lease}}","epoch":{{epoch}},"status":"paused"}""",
                HttpStatusCode.UnprocessableEntity),
            ("epoch zero", $$"""{"lease_id":"{{lease}}","epoch":0}""", HttpStatusCode.UnprocessableEntity),
            ("non-object", "[]", HttpStatusCode.UnprocessableEntity),
            ("oversize", $$"""{"lease_id":"{{lease}}","epoch":{{epoch}}}""" + new string(' ', 1100),
                HttpStatusCode.RequestEntityTooLarge),
        };
        var before = await world.SnapshotAsync(held.JobId);
        foreach (var (label, json, expected) in invalid)
        {
            var answer = await world.BeatRawAsync(held.Agent, held.JobId, json);

            answer.Status.ShouldBe(expected, label);
            answer.ErrorCode.ShouldBe(
                expected == HttpStatusCode.RequestEntityTooLarge ? "payload_too_large" : "request_invalid", label);
            (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
        }

        (await world.BeatAsync(held)).Status.ShouldBe(HttpStatusCode.OK, "positive control: the same lease with a valid body");
    }

    [Fact]
    public async Task HeartbeatAndClaim_FromMemberSessionOrCiToken_403Forbidden()
    {
        await using var world = await StartAsync();
        var held = await world.HoldAsync();
        (await world.ClaimAsync(held.Agent)).Status.ShouldBe(HttpStatusCode.OK, "positive control: an agent claims");
        (await world.BeatAsync(held)).Status.ShouldBe(HttpStatusCode.OK, "positive control: an agent beats");
        var before = await world.SnapshotAsync(held.JobId);
        var member = TenancyApiFactory.Resolved(user: world.Admin, orgHeader: world.Org);

        await ShouldBeForbiddenAsync(world.Client, member, held, "member session");

        var (secret, _) = await IngestBearer.CreateTokenAsync(world.Client, member, world.Project, "ci-job-routes");
        var exchanged = await IngestBearer.ExchangeAsync(world.Client, secret);
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);
        using var ciClient = IngestBearer.WithBearer(world.Host, exchanged.Text("token")!);
        await ShouldBeForbiddenAsync(ciClient, _ => { }, held, "CI token");
        (await world.SnapshotAsync(held.JobId)).ShouldBeUnchangedFrom(before);
    }

    private static async Task ShouldBeForbiddenAsync(
        HttpClient client, Action<HttpRequestHeaders> caller, HeldJob held, string label)
    {
        var claim = await client.SendAsync(HttpMethod.Post, "/v1/agents/jobs/claim", caller, null, NewKey());
        claim.Status.ShouldBe(HttpStatusCode.Forbidden, label);
        claim.ErrorCode.ShouldBe("forbidden", label);

        var beat = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/jobs/{held.JobId:D}/heartbeat",
            caller,
            new { lease_id = held.LeaseId, epoch = held.Epoch });
        beat.Status.ShouldBe(HttpStatusCode.Forbidden, label);
        beat.ErrorCode.ShouldBe("forbidden", label);
    }
}
