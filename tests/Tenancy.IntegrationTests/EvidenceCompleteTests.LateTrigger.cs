using System.Net;
using Evidgate.Modules.Orchestrator.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>A file that becomes ready asks its run for a new comparison in the completion's own transaction.</summary>
public sealed partial class EvidenceCompleteTests
{
    [Theory]
    [InlineData(true, 1L)]
    [InlineData(false, 0L)]
    public async Task Complete_RunFile_AsksForALateComparisonOnlyWhenTheFileIsAccepted(bool accepted, long expected)
    {
        await using var world = await StartAsync(Writer());
        var runId = await SeedRunAsync(world);
        await InsertKindPolicyAsync(world);
        var (artifactId, stagingKey, _) = await MintAndUploadAsync(world, runId, GoodBody);
        if (!accepted)
        {
            await _store.PutAsync(stagingKey, OtherBody);
        }

        var answer = await CompleteAsync(world, artifactId, NewKey());
        var again = await CompleteAsync(world, artifactId, NewKey());

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        again.Status.ShouldBe(HttpStatusCode.OK, again.ErrorMessage);
        answer.Text("state").ShouldBe(accepted ? "ready" : "rejected");
        (await LateRequestsAsync(world, runId)).ShouldBe(expected);
    }

    private Task<long> LateRequestsAsync(World world, Guid runId) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.outbox where task_type = '{RunReconcileContract.OutboxTaskType}' "
            + $"and idempotency_key like 'orchestrator:run:{runId:D}:reconcile:late:%' "
            + "and payload ->> 'late_evidence' = 'true'");
}
