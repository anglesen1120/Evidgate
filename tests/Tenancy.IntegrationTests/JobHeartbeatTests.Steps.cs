using System.Net;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One job as its holder sees it right after a claim.</summary>
internal sealed record HeldJob(
    LeaseAgent Agent, Guid Run, Guid JobId, Guid LeaseId, int Epoch, DateTimeOffset ExpiresAt);

/// <summary>Everything a refused call must leave as it found it: the job, its leases and its audit rows.</summary>
internal sealed record JobSnapshot(JobRow Job, List<LeaseRow> Leases, long AuditRows)
{
    internal void ShouldBeUnchangedFrom(JobSnapshot before)
    {
        Job.ShouldBe(before.Job);
        Leases.ShouldBe(before.Leases, ignoreOrder: false);
        AuditRows.ShouldBe(before.AuditRows);
    }
}

/// <summary>Arrange and observe steps shared by the heartbeat and cancel suites; every one goes through a real route.</summary>
internal static class HeartbeatSteps
{
    /// <summary>One queued job of the agent's pool, claimed by that agent.</summary>
    internal static async Task<HeldJob> HoldAsync(
        this JobLeaseWorld world, LeaseAgent? agent = null, Guid? run = null, string? specHash = null)
    {
        var owner = agent ?? await world.SeedAgentAsync(await world.SeedPoolAsync());
        var runId = run ?? await world.SeedRunAsync();
        var jobId = await world.SeedJobAsync(owner.PoolId, runId: runId, specHash: specHash);

        return await world.ClaimNextAsync(owner, runId, jobId);
    }

    /// <summary>Claims as <paramref name="agent"/> and expects the claim to hand out <paramref name="jobId"/>.</summary>
    internal static async Task<HeldJob> ClaimNextAsync(this JobLeaseWorld world, LeaseAgent agent, Guid run, Guid jobId)
    {
        var claimed = await world.ClaimAsync(agent);
        claimed.Status.ShouldBe(HttpStatusCode.OK, claimed.ErrorMessage);
        var job = ClaimedJob(claimed).ShouldNotBeNull("the pool's queued job is handed out");
        job.GetProperty("job_id").GetGuid().ShouldBe(jobId);

        return new HeldJob(
            agent,
            run,
            jobId,
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32(),
            job.GetProperty("expires_at").GetDateTimeOffset());
    }

    /// <summary>The <c>job</c> member of a claim answer, or null when the pool had nothing to hand out.</summary>
    internal static JsonElement? ClaimedJob(ApiAnswer claim) =>
        claim.Body.TryGetProperty("job", out var job) && job.ValueKind == JsonValueKind.Object ? job : null;

    internal static Task<ApiAnswer> BeatAsync(this JobLeaseWorld world, HeldJob held, string? status = null) =>
        world.HeartbeatAsync(held.Agent, held.JobId, held.LeaseId, held.Epoch, status);

    /// <summary>A heartbeat whose body is spelled by the case, for the shapes a serialised object cannot produce.</summary>
    internal static Task<ApiAnswer> BeatRawAsync(this JobLeaseWorld world, LeaseAgent agent, Guid jobId, string json) =>
        world.Client.SendRawAsync(HttpMethod.Post, $"/v1/jobs/{jobId:D}/heartbeat", JobLeaseWorld.As(agent), json);

    internal static async Task<JobSnapshot> SnapshotAsync(this JobLeaseWorld world, Guid jobId) =>
        new(
            await world.JobAsync(jobId),
            await world.LeasesAsync(jobId),
            await world.CountAsync(
                $"select count(*) from public.audit_log where object_type = 'job' and object_id = '{jobId:D}'"));

    /// <summary>The rows with this action about this job, as the audit trail holds them.</summary>
    internal static Task<long> AuditAsync(this JobLeaseWorld world, string action, Guid jobId) =>
        world.CountAsync(
            $"select count(*) from public.audit_log where action = '{action}' and object_type = 'job' and object_id = '{jobId:D}'");

    /// <summary>A cancel of the run by the organization's admin, the route a member uses.</summary>
    internal static Task<ApiAnswer> CancelRunAsync(this JobLeaseWorld world, Guid run) =>
        world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{run:D}/cancel",
            TenancyApiFactory.Resolved(user: world.Admin, orgHeader: world.Org),
            new { reason = "lease test" },
            NewKey());

    /// <summary>A canceled run leaves no job that could still be handed out or reported on, and no live lease.</summary>
    internal static async Task ShouldHaveNothingOpenAsync(this JobLeaseWorld world, Guid run)
    {
        (await world.CountAsync(
            $"select count(*) from public.job where run_id = '{run:D}' and state in ('queued', 'leased', 'running')"))
            .ShouldBe(0, "no job of a canceled run stays open");
        (await world.CountAsync(
            $"""
             select count(*) from public.job_lease l
               join public.job j on j.org_id = l.org_id and j.id = l.job_id
              where j.run_id = '{run:D}' and l.outcome = 'active'
             """))
            .ShouldBe(0, "no lease of a canceled run stays active");
    }
}
