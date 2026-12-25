using System.Globalization;
using System.Net;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The ending suites' helpers: an agent finalize, the stored finish reason and the slot a job's shard owns.</summary>
internal sealed partial class JobLeaseWorld
{
    /// <summary>Sends the holder's finalize for its job's shard with the run's own manifest hash.</summary>
    internal async Task<ApiAnswer> FinalizeHeldAsync(
        LeaseAgent agent, Guid runId, Guid jobId, long lastSequence, int count)
    {
        var shard = await ShardOfAsync(jobId);
        var shardIndex = int.Parse(shard["shard-".Length..], CultureInfo.InvariantCulture);
        var manifestHash = await ManifestHashAsync(runId);
        return await Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            As(agent),
            new
            {
                producer_id = shard,
                shard = shardIndex,
                last_sequence = lastSequence,
                count,
                manifest_hash = manifestHash,
            },
            NewKey());
    }

    /// <summary>Sends one passed <c>test.finished</c> per planned execution, in plan order, as the holder at its epoch.</summary>
    internal async Task EndingEmitPassedAsync(
        LeaseAgent agent,
        Guid runId,
        Guid jobId,
        string shard,
        int epoch,
        IReadOnlyList<PlannedExecutionRow> plan)
    {
        var events = plan
            .Select((row, index) => AgentEvent(
                Guid.CreateVersion7(), row.ExecutionKey, index + 1, jobId, epoch, shard))
            .ToArray();
        var answer = await PostAgentEventsAsync(agent, runId, events);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
    }

    /// <summary>The job's stored finish reason, or an empty string when none was written.</summary>
    internal Task<string> FinishReasonAsync(Guid jobId) =>
        _fixture.ScalarAsync<string>(
            Database, $"select coalesce(finish_reason, '') from public.job where id = '{jobId:D}'");

    /// <summary>Whether the producer slot of the job's own shard has been closed; false when no slot exists.</summary>
    internal Task<bool> SlotClosedByJobAsync(Guid jobId) =>
        _fixture.ScalarAsync<bool>(
            Database,
            $"""
             select coalesce((select ps.closed_at is not null
                                from public.producer_slot ps
                                join public.job j on j.org_id = ps.org_id and j.run_id = ps.run_id
                                                 and j.shard_id = ps.producer_id
                               where j.id = '{jobId:D}'), false)
             """);
}
