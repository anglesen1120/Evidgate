using System.Net;
using System.Text.Json;
using Evidgate.Evaluation;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>Slot ownership, attempt history and the claim/ingest race of agent ingest.</summary>
[Trait("Category", "Docker")]
public sealed partial class AgentIngestTests
{
    [Fact]
    public async Task Events_CiAndAgentSameProducer_BothOrders_SecondBinder403SlotTaken()
    {
        await using var world = await StartAsync();
        var poolA = await world.SeedPoolAsync();
        var agentA = await world.SeedAgentAsync(poolA);
        var poolB = await world.SeedPoolAsync();
        var agentB = await world.SeedAgentAsync(poolB);
        var (runA, jobA, shardA, planA) = await SeedPlannedRunAsync(world, agentA);
        var (runB, jobB, shardB, planB) = await SeedPlannedRunAsync(world, agentB);
        var (ci, tokenId) = await world.CiClientAsync();
        using var ciClient = ci;

        // CI binds first: the agent that holds the job is refused on the slot.
        var ciFirst = await IngestQaRequests.PostEventsAsync(
            ciClient,
            runA,
            IngestQaRequests.Batch(IngestQaRequests.Event(
                Guid.CreateVersion7(), planA[0].ExecutionKey, 1, producerId: shardA)));
        ciFirst.Status.ShouldBe(HttpStatusCode.OK, ciFirst.ErrorMessage);
        var heldA = await world.ClaimLeaseAsync(agentA);
        heldA.JobId.ShouldBe(jobA);
        var agentSecond = await world.PostAgentEventsAsync(
            agentA,
            runA,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), planA[1].ExecutionKey, 2, jobA, heldA.Epoch, shardA));
        agentSecond.Status.ShouldBe(HttpStatusCode.Forbidden, agentSecond.ErrorMessage);
        agentSecond.ErrorCode.ShouldBe("producer_slot_taken");
        await BoundOwnerAsync(world, runA, shardA, tokenId);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{runA:D}' and job_id = '{jobA:D}'")).ShouldBe(0);

        // Agent binds first: CI is refused on the slot and writes nothing.
        var heldB = await world.ClaimLeaseAsync(agentB);
        heldB.JobId.ShouldBe(jobB);
        var agentFirst = await world.PostAgentEventsAsync(
            agentB,
            runB,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), planB[0].ExecutionKey, 1, jobB, heldB.Epoch, shardB));
        agentFirst.Status.ShouldBe(HttpStatusCode.OK, agentFirst.ErrorMessage);
        var ciSecond = await IngestQaRequests.PostEventsAsync(
            ciClient,
            runB,
            IngestQaRequests.Batch(IngestQaRequests.Event(
                Guid.CreateVersion7(), planB[1].ExecutionKey, 2, producerId: shardB)));
        ciSecond.Status.ShouldBe(HttpStatusCode.Forbidden, ciSecond.ErrorMessage);
        ciSecond.ErrorCode.ShouldBe("producer_slot_taken");
        (await world.ScalarAsync<string>(
            $"select bound_token_jti from public.producer_slot where run_id = '{runB:D}' and producer_id = '{shardB}'"))
            .ShouldBe($"job:{jobB:D}");
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{runB:D}' and job_id = '{jobB:D}'")).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where run_id = '{runB:D}' and sequence = 2")).ShouldBe(0);
    }

    [Fact]
    public async Task Events_FailedAttemptThenPassedAfterTakeover_HeldAndEvaluatedNotCleanPass()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var holder1 = await world.SeedAgentAsync(pool);
        var holder2 = await world.SeedAgentAsync(pool);
        var (run, job, shard, plan) = await SeedPlannedRunAsync(world, holder1, inShard: 1);
        var key = plan[0].ExecutionKey;
        var first = await world.ClaimLeaseAsync(holder1);

        (await world.PostAgentEventsAsync(
            holder1, run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 1, job, first.Epoch, shard, attemptNo: 1, status: "failed")))
            .Status.ShouldBe(HttpStatusCode.OK);
        await world.SetLeaseEndAsync(first.LeaseId, TimeSpan.FromSeconds(-5));
        var second = await world.ClaimLeaseAsync(holder2);
        second.Epoch.ShouldBe(2);
        (await world.PostAgentEventsAsync(
            holder2, run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), key, 1, job, second.Epoch, shard, attemptNo: 2, status: "passed")))
            .Status.ShouldBe(HttpStatusCode.OK);

        var historySql = $"select coalesce(string_agg(attempt_no || ':' || raw_status, ',' order by attempt_no), '') "
            + $"from public.case_attempt where org_id = '{world.Org:D}' and job_id = '{job:D}'";
        (await world.ScalarAsync<string>(historySql)).ShouldBe("1:failed,2:passed");
        var resend = await world.PostAgentEventsAsync(
            holder2, run, JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), key, 2, job, second.Epoch, shard, attemptNo: 1, status: "passed"));
        resend.Status.ShouldBe(HttpStatusCode.Conflict, resend.ErrorMessage);
        resend.ErrorCode.ShouldBe("duplicate_different_payload");
        (await world.ScalarAsync<string>(historySql)).ShouldBe("1:failed,2:passed");

        var attempts = (await world.ScalarAsync<string>(historySql)).Split(',')
            .Select(part =>
            {
                var fields = part.Split(':');
                return new CaseAttemptInput(
                    key,
                    plan[0].CaseId,
                    int.Parse(fields[0], System.Globalization.CultureInfo.InvariantCulture),
                    fields[1] == "failed" ? CaseStatus.Failed : CaseStatus.Passed);
            })
            .ToArray();
        var evidence = new EvidenceRevisionInput(
            1,
            false,
            [],
            [new CaseResultInput(plan[0].CaseId, "case-0", "suite-0", CaseStatus.Passed)],
            new SuiteCoverageInput("suite-0", 1, 1))
        {
            Attempts = attempts,
        };
        var policy = new PolicyRevisionInput(["case-0"], [], [], [], 0, [], false);
        var result = new PolicyEvaluator().Evaluate(
            evidence, policy, new ExceptionsSnapshotInput(DateTimeOffset.UtcNow, [], []));

        result.Outcome.ShouldBe(EvaluationOutcome.AllPassed);
        result.Decision.ShouldNotBe(EvaluationDecision.Pass);
        result.Reasons.ShouldContain(EvaluationReason.FlakyBudgetExceeded);
    }

    [Fact]
    public async Task Events_OldEpochIngestRacingTakeoverClaim_NeverLostOrStaleAtLiveEpoch()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var holder1 = await world.SeedAgentAsync(pool);
        var holder2 = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1);
        await world.SeedSlotAsync(run, shard);
        var activeAgent = holder1;
        var active = await world.ClaimLeaseAsync(holder1);

        // Four takeovers: the job's fifth lease is its last.
        const int Rounds = 4;
        for (var round = 0; round < Rounds; round++)
        {
            await world.SetLeaseEndAsync(active.LeaseId, TimeSpan.FromSeconds(-5));
            var otherAgent = ReferenceEquals(activeAgent, holder1) ? holder2 : holder1;
            var claimTask = world.ClaimAsync(otherAgent);
            var ingestTask = world.PostAgentEventsAsync(
                activeAgent,
                run,
                JobLeaseWorld.AgentEvent(
                    Guid.CreateVersion7(), plan[0].ExecutionKey, round + 1, job, active.Epoch, shard,
                    attemptNo: round + 1));
            await Task.WhenAll(claimTask, ingestTask);

            // A claim that finds the job locked by the racing ingest skips it; the next one takes it over.
            var claim = await claimTask;
            if (claim.Body.GetProperty("job").ValueKind == JsonValueKind.Null)
            {
                claim = await world.ClaimAsync(otherAgent);
            }

            var next = HeldOf(claim, $"round {round}: takeover claim");
            next.Epoch.ShouldBe(active.Epoch + 1, $"round {round}");
            var ingest = await ingestTask;
            ingest.Status.ShouldBe(HttpStatusCode.OK, $"round {round}: {ingest.ErrorMessage}");

            active = next;
            activeAgent = otherAgent;
        }

        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where org_id = '{world.Org:D}' and job_id = '{job:D}'")).ShouldBe(Rounds);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.event where job_id = '{job:D}' and stale "
            + $"and epoch = (select epoch from public.job where id = '{job:D}')")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where org_id = '{world.Org:D}' and job_id = '{job:D}'"))
            .ShouldBe(await world.ScalarAsync<long>(
                $"select count(*) from public.event where job_id = '{job:D}' and not stale"),
                "attempts exist for live events only");
    }

    [Fact]
    public async Task Events_LiveIngestRacingRunCancel_NeverErrorsAndEndsCanceled()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var (run, job, shard, plan) = await SeedPlannedRunAsync(world, agent, inShard: 1);
        var held = await world.ClaimLeaseAsync(agent);
        var admin = TenancyApiFactory.Resolved(user: world.Admin, orgHeader: world.Org);
        var cancelTask = world.Client.SendAsync(
            HttpMethod.Post, $"/v1/runs/{run:D}/cancel", admin, new { reason = "race" }, NewKey());
        var ingestTask = world.PostAgentEventsAsync(
            agent,
            run,
            JobLeaseWorld.AgentEvent(Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, held.Epoch, shard));
        await Task.WhenAll(cancelTask, ingestTask);

        var cancelled = await cancelTask;
        var ingested = await ingestTask;
        cancelled.Status.ShouldBe(HttpStatusCode.Accepted, cancelled.ErrorMessage);
        ingested.Status.ShouldBe(HttpStatusCode.OK, ingested.ErrorMessage);
        IngestQaRequests.Acks(ingested).Count.ShouldBe(1);
        (await world.RunStateAsync(run)).ShouldBe("canceled");
        (await world.ScalarAsync<long>($"select count(*) from public.event where run_id = '{run:D}'")).ShouldBe(1);
        (await world.ScalarAsync<long>(
            $"select count(*) from public.run_cancel_request where run_id = '{run:D}'")).ShouldBe(1);
    }

    private static async Task BoundOwnerAsync(JobLeaseWorld world, Guid runId, string producerId, Guid expected)
    {
        var owner = await world.ScalarAsync<string>(
            $"select bound_token_jti from public.producer_slot where run_id = '{runId:D}' and producer_id = '{producerId}'");
        owner.ShouldBe(expected.ToString("D"));
    }

    private static ClaimedLease HeldOf(ApiAnswer answer, string label)
    {
        answer.Status.ShouldBe(HttpStatusCode.OK, label + ": " + answer.ErrorMessage);
        var job = answer.Body.GetProperty("job");
        job.ValueKind.ShouldNotBe(JsonValueKind.Null, label);

        return new ClaimedLease(
            job.GetProperty("job_id").GetGuid(),
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32());
    }
}
