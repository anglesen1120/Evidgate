using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// An agent holding a live lease raises its upload through the same optional <c>sensitivity</c> member: the answer
/// reports the stored value, the row carries it, and <c>normal</c> is refused 422 with no row.
/// </summary>
public sealed partial class AgentWriteTests
{
    [Fact]
    public async Task LeaseHoldingAgent_SensitivitySensitive_RaisesAndNormalRefused()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('s');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);
        await world.ClaimHeldAsync(agent, run, job.JobId);
        var body = TraceBody();
        var checksum = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body));
        object Wire(string? sensitivity) => new
        {
            run_id = run,
            producer_id = job.ProducerId,
            execution_key = executionKey,
            attempt_no = 1,
            kind = "trace",
            media_type = ZipType,
            bytes = body.LongLength,
            sha256 = checksum,
            sensitivity,
        };

        var refused = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/artifacts/upload-url", JobLeaseWorld.As(agent), Wire("normal"), NewKey());
        var raised = await world.Client.SendAsync(
            HttpMethod.Post, "/v1/artifacts/upload-url", JobLeaseWorld.As(agent), Wire("sensitive"), NewKey());

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity);
        refused.ErrorCode.ShouldBe("request_invalid");
        raised.Status.ShouldBe(HttpStatusCode.OK, raised.ErrorMessage);
        raised.Text("sensitivity").ShouldBe("sensitive");
        var artifactId = raised.Id("artifact_id");
        (await world.ScalarAsync<string>(
            $"select sensitivity from public.artifact where id = '{artifactId:D}'")).ShouldBe("sensitive");
    }
}
