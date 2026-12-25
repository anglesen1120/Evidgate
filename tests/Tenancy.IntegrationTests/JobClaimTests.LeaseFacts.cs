using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The lease answer carries what the holder needs to send and finalize its shard from the answer alone.</summary>
public sealed partial class JobClaimTests
{
    [Fact]
    public async Task Claim_FirstLease_AnswersProducerShardManifestDisabledKindsAndAttemptOffset()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var capture = $$"""
            {"schema_version":1,"run_id":"{{run:D}}","project_id":"{{world.Project:D}}","kinds":{
              "screenshot":{"capture_enabled":true,"redaction_rules":[]},
              "trace":{"capture_enabled":false,"redaction_rules":[]},
              "video":{"capture_enabled":false,"redaction_rules":[]} } }
            """;
        await world.ExecuteAsync($"update public.run set capture_config = '{capture}' where id = '{run:D}'");
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var shardIndex = int.Parse(shard["shard-".Length..], CultureInfo.InvariantCulture);
        var key = Guid.NewGuid().ToString("N");

        var held = Held(await world.ClaimAsync(agent, key));

        held.GetProperty("producer_id").GetString().ShouldBe(shard);
        held.GetProperty("shard").GetInt32().ShouldBe(shardIndex);
        (await world.ScalarAsync<int>(
            $"select shard_index from public.producer_slot where org_id = '{world.Org:D}' and run_id = '{run:D}' "
            + $"and producer_id = '{shard}'")).ShouldBe(shardIndex);
        held.GetProperty("manifest_hash").GetString().ShouldBe(await world.ManifestHashAsync(run));
        held.GetProperty("disabled_kinds").EnumerateArray().Select(kind => kind.GetString()!)
            .ShouldBe(["trace", "video"]);
        held.GetProperty("attempt_offset").GetInt32().ShouldBe(0);

        // A finalize body built only from the claim answer's members is accepted by the real route.
        var finalized = await FinalizeFromAnswerAsync(world, agent, run, held, lastSequence: 0, count: 0);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);

        // An idempotent replay answers the same members, not defaults.
        var replay = Held(await world.ClaimAsync(agent, key));
        JsonNode.DeepEquals(JsonNode.Parse(held.GetRawText()), JsonNode.Parse(replay.GetRawText()))
            .ShouldBeTrue(replay.GetRawText());
    }

    [Fact]
    public async Task Claim_SecondHolderAfterALiveFailedAttempt1_AnswersAttemptOffsetOne_AndFinalizesFromTheAnswer()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync(cap: 1);
        var first = await world.SeedAgentAsync(pool);
        var second = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = await world.SeedJobAsync(pool, runId: run);
        var shard = await world.ShardOfAsync(job);
        var plan = await world.SeedPlanAsync(run, shard, inShard: 1);
        var held = Held(await world.ClaimAsync(first));
        var failed = await world.PostAgentEventsAsync(
            first,
            run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), plan[0].ExecutionKey, 1, job, held.GetProperty("epoch").GetInt32(), shard,
                attemptNo: 1, status: "failed"));
        failed.Status.ShouldBe(HttpStatusCode.OK, failed.ErrorMessage);
        await world.SetLeaseEndAsync(held.GetProperty("lease_id").GetGuid(), TimeSpan.FromSeconds(-5));

        var theirs = Held(await world.ClaimAsync(second));

        var shardIndex = int.Parse(shard["shard-".Length..], CultureInfo.InvariantCulture);
        theirs.GetProperty("job_id").GetGuid().ShouldBe(job);
        theirs.GetProperty("epoch").GetInt32().ShouldBe(2);
        theirs.GetProperty("producer_id").GetString().ShouldBe(shard);
        theirs.GetProperty("shard").GetInt32().ShouldBe(shardIndex);
        theirs.GetProperty("manifest_hash").GetString().ShouldBe(await world.ManifestHashAsync(run));
        theirs.GetProperty("attempt_offset").GetInt32().ShouldBe(1);

        var next = 1 + theirs.GetProperty("attempt_offset").GetInt32();
        var passed = await world.PostAgentEventsAsync(
            second,
            run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), plan[0].ExecutionKey, 2, job, theirs.GetProperty("epoch").GetInt32(), shard,
                attemptNo: next, status: "passed"));
        passed.Status.ShouldBe(HttpStatusCode.OK, passed.ErrorMessage);
        var finalized = await FinalizeFromAnswerAsync(world, second, run, theirs, lastSequence: 2, count: 2);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
    }

    private static Task<ApiAnswer> FinalizeFromAnswerAsync(
        JobLeaseWorld world, LeaseAgent agent, Guid runId, JsonElement claim, long lastSequence, int count) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            JobLeaseWorld.As(agent),
            new
            {
                producer_id = claim.GetProperty("producer_id").GetString(),
                shard = claim.GetProperty("shard").GetInt32(),
                last_sequence = lastSequence,
                count,
                manifest_hash = claim.GetProperty("manifest_hash").GetString(),
            },
            Guid.NewGuid().ToString("N"));
}
