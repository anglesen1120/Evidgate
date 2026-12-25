using System.Net;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>What a claim does with a job its pool can no longer run: set aside once, with the reason that unfitted it.</summary>
public sealed partial class JobClaimTests
{
    [Theory]
    [InlineData("ingest_only")]
    [InlineData("engine_family")]
    [InlineData("engine_version")]
    [InlineData("platform")]
    [InlineData("cancel")]
    [InlineData("profile_removed")]
    [InlineData("project_removed")]
    [InlineData("requirement_unreadable")]
    [InlineData("slot_missing")]
    public async Task Claim_JobThePoolCanNoLongerRun_IsSetAsideOnce_AndTheNextJobIsLeased(string cause)
    {
        await using var world = await StartAsync();
        var pool = cause == "project_removed"
            ? await world.SeedPoolAsync(projects: [world.Project, world.Specs.SiblingProject])
            : await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var bad = cause == "requirement_unreadable"
            ? await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(300), requirement: "{}")
            : await world.SeedJobAsync(pool, age: TimeSpan.FromSeconds(300));
        var good = await world.SeedJobAsync(
            pool,
            age: TimeSpan.FromSeconds(60),
            project: cause == "project_removed" ? world.Specs.SiblingProject : null,
            requirement: RequirementThePatchedPoolMeets(cause));
        await MakeUnsuitableAsync(world, pool, bad, cause);

        var claimed = await world.ClaimAsync(agent);
        if (cause is "profile_removed" or "ingest_only")
        {
            // No job of a pool without a profile, or whose adapter only ingests, can run.
            ShouldBeEmpty(claimed);
            (await world.JobAsync(good)).ShouldBe(new JobRow("unschedulable", 0, 2));
        }
        else
        {
            JobId(claimed).ShouldBe(good);
        }

        (await world.JobAsync(bad)).ShouldBe(new JobRow("unschedulable", 0, 2));
        (await world.LeasesAsync(bad)).ShouldBeEmpty();
        (await AuditAsync(world, "job.unschedulable", bad)).ShouldBe(1);
        (await AuditAsync(world, "job.claim", bad)).ShouldBe(0);
        (await world.ScalarAsync<string>(
            $"""
             select metadata ->> 'reason' from public.audit_log
              where org_id = '{world.Org:D}' and action = 'job.unschedulable' and object_id = '{bad:D}'
             """)).ShouldBe(cause);

        // The set-aside job is never looked at again: the pool drains and the reason is recorded once.
        ShouldBeEmpty(await world.ClaimAsync(agent));
        (await AuditAsync(world, "job.unschedulable", bad)).ShouldBe(1);
        (await world.JobAsync(bad)).ShouldBe(new JobRow("unschedulable", 0, 2));
    }

    [Fact]
    public async Task Claim_PoolCapabilityWithADroppedProtocolMajor_Answers422_AndLeavesTheJobQueued()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        await world.ExecuteAsync(
            $"update public.agent_pool set capability = jsonb_set(capability, '{{protocol,major}}', '2'::jsonb) "
            + $"where id = '{pool:D}'");

        var refused = await world.ClaimAsync(agent);

        refused.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, refused.Body.GetRawText());
        refused.ErrorCode.ShouldBe("unsupported_protocol_major");
        (await world.JobAsync(job)).ShouldBe(new JobRow("queued", 0, 1));
        (await world.LeasesAsync(job)).ShouldBeEmpty();
        (await AuditAsync(world, "job.claim", job)).ShouldBe(0);
        (await AuditAsync(world, "job.unschedulable", job)).ShouldBe(0);

        await world.ExecuteAsync(
            $"update public.agent_pool set capability = jsonb_set(capability, '{{protocol,major}}', '1'::jsonb) "
            + $"where id = '{pool:D}'");
        JobId(await world.ClaimAsync(agent)).ShouldBe(job);
    }

    private static string? RequirementThePatchedPoolMeets(string cause)
    {
        var requirement = JobLeaseWorld.Profile().ToRequirement(1);

        return cause switch
        {
            "engine_family" => JobSpecCodec.Write(requirement with { EngineFamily = "cypress" }),
            "engine_version" => JobSpecCodec.Write(requirement with { EngineVersion = "1.51.0" }),
            "platform" => JobSpecCodec.Write(requirement with { Platform = "darwin" }),
            "cancel" => JobSpecCodec.Write(requirement with { NeedsCancel = false }),
            _ => null,
        };
    }

    private static async Task MakeUnsuitableAsync(JobLeaseWorld world, Guid pool, Guid job, string cause)
    {
        if (cause == "slot_missing")
        {
            await world.ExecuteAsync(
                $"delete from public.producer_slot s using public.job j where j.id = '{job:D}' "
                + "and s.org_id = j.org_id and s.run_id = j.run_id and s.producer_id = j.shard_id");
            return;
        }

        if (cause == "profile_removed")
        {
            await world.ExecuteAsync($"update public.agent_pool set execution_profile = null where id = '{pool:D}'");
            return;
        }

        if (cause == "project_removed")
        {
            await world.ExecuteAsync(
                $"delete from public.agent_pool_project where org_id = '{world.Org:D}' and pool_id = '{pool:D}' "
                + $"and project_id = '{world.Project:D}'");
            return;
        }

        if (cause == "requirement_unreadable")
        {
            return;
        }

        var patch = cause switch
        {
            "ingest_only" => "jsonb_set(capability, '{mode}', '\"ingest_only\"')",
            "engine_family" => "jsonb_set(capability, '{engine,family}', '\"cypress\"')",
            "engine_version" => "jsonb_set(capability, '{engine,version}', '\"1.51.0\"')",
            "platform" => "jsonb_set(capability, '{platforms}', '[\"darwin\"]'::jsonb)",
            "cancel" => "jsonb_set(capability, '{supports,cancel}', 'false'::jsonb)",
            _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "not a capability cause"),
        };
        await world.ExecuteAsync($"update public.agent_pool set capability = {patch} where id = '{pool:D}'");
    }
}
