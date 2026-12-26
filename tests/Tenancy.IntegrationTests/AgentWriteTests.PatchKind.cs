using System.Net;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A <c>patch</c> artifact is written by the server only: a lease-holding agent gets <c>kind_disabled</c>, with a
/// project policy row that enables it as much as without one.
/// </summary>
public sealed partial class AgentWriteTests
{
    [Fact]
    public async Task LeaseHoldingAgent_Patch_IsKindDisabled_WithAndWithoutAProjectRow()
    {
        var storage = new RecordingObjectStorage();
        await using var world = await JobLeaseWorld.StartWithStorageAsync(_fixture, _hosts, storage);
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var executionKey = ExecutionKey('e');
        var job = await world.SeedAgentJobAsync(pool, run);
        await world.PlanKeyAsync(run, executionKey, job.ProducerId);
        await world.SeedSlotAsync(run, job.ProducerId, job.ShardIndex);
        await world.ClaimHeldAsync(agent, run, job.JobId);
        var body = new
        {
            run_id = run,
            producer_id = job.ProducerId,
            execution_key = executionKey,
            attempt_no = 1,
            kind = "patch",
            media_type = "application/json",
            bytes = 128,
            sha256 = "sha256:" + new string('b', 64),
        };

        var withoutRow = await UploadUrlAsAsync(world, agent, body);
        await world.ExecuteAsync(
            "insert into public.artifact_kind_policy "
            + "(id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled) "
            + $"values ('{Guid.CreateVersion7()}', '{world.Org}', '{world.Project}', 'patch', 65536, "
            + "array['application/json'], 'normal', true)");
        var withRow = await UploadUrlAsAsync(world, agent, body);

        foreach (var answer in new[] { withoutRow, withRow })
        {
            answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
            answer.ErrorCode.ShouldBe("kind_disabled");
        }

        (await world.CountAsync($"select count(*) from public.artifact where kind = 'patch' and org_id = '{world.Org}'"))
            .ShouldBe(0);

        // The same agent and lease do upload another kind, so the refusal is the kind's.
        var control = await UploadUrlAsAsync(
            world, agent, UploadBody(run, job.ProducerId, executionKey, 1, TraceBody()));
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);
    }
}
