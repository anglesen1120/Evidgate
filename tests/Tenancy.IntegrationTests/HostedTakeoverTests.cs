using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What a hosted worker may still do once its lease is gone: nothing, whoever takes the job next; a repeated claim
/// replays the live lease, and a lost side-effecting job is not handed out again.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedTakeoverTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task LostLease_HostedHolderIsRefusedOnEveryWrite_AndTheNextHolderFinalizesOnce()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        var queued = await HostedChain.QueueAsync(hosted);
        var first = await HostedChain.AddWorkerAsync(hosted);
        var second = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var lost = await HostedChain.ClaimJobAsync(client, first);
        var artifact = await HostedChain.UploadAsync(client, storage, lost, queued.ExecutionKey);
        await RequeueByLeaseExpiryAsync(hosted, lost);

        await ShouldRefuseEveryWriteAsync(hosted, lost, queued, artifact);
        var taken = await HostedChain.ClaimJobAsync(client, second);
        taken.JobId.ShouldBe(lost.JobId);
        taken.Epoch.ShouldBe(lost.Epoch + 1);
        await ShouldRefuseEveryWriteAsync(hosted, lost, queued, artifact);

        var events = await HostedChain.EventsAsync(client, taken, HostedChain.Event(taken, queued.ExecutionKey));
        events.Status.ShouldBe(HttpStatusCode.OK, events.Body.GetRawText());
        var key = RegistryApi.NewKey();
        var finalized = await HostedChain.FinalizeAsync(client, taken, key: key);
        finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.Body.GetRawText());
        var once = await HostedChain.RunRowsAsync(hosted, queued.RunId);
        foreach (var repeat in new[] { key, RegistryApi.NewKey() })
        {
            var again = await HostedChain.FinalizeAsync(client, taken, key: repeat);
            again.Status.ShouldBe(HttpStatusCode.Accepted, again.Body.GetRawText());
        }

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(once);
        await ShouldRefuseEveryWriteAsync(hosted, lost, queued, artifact);
    }

    [Fact]
    public async Task LostLease_OfAnAgent_StillStoresItsLateEventsStale_OnTheSameRoute()
    {
        await using var agents = await JobLeaseWorld.StartAsync(fixture, hosts);
        var pool = await agents.SeedPoolAsync();
        var first = await agents.SeedAgentAsync(pool);
        var second = await agents.SeedAgentAsync(pool);
        var run = await agents.SeedRunAsync();
        var job = await agents.SeedJobAsync(pool, runId: run);
        var shard = await agents.ShardOfAsync(job);
        var plan = await agents.SeedPlanAsync(run, shard, inShard: 1);
        await agents.SeedSlotAsync(run, shard);
        var lost = await agents.ClaimLeaseAsync(first);
        await agents.SetLeaseEndAsync(lost.LeaseId, TimeSpan.FromSeconds(-5));
        await agents.OrgSweepHandler().SweepOrganizationAsync(agents.Org, TestContext.Current.CancellationToken);
        var taken = await agents.ClaimLeaseAsync(second);
        taken.Epoch.ShouldBe(lost.Epoch + 1);

        var late = await agents.PostAgentEventsAsync(
            first,
            run,
            JobLeaseWorld.AgentEvent(
                Guid.CreateVersion7(), plan[0].ExecutionKey, 99, job, lost.Epoch, shard, status: "failed"));

        late.Status.ShouldBe(HttpStatusCode.OK, late.ErrorMessage);
        (await agents.ScalarAsync<long>(
            $"select count(*) from public.event where job_id = '{job:D}' and stale and epoch = {lost.Epoch}"))
            .ShouldBe(1);
        (await agents.ScalarAsync<long>(
            $"select count(*) from public.case_attempt where job_id = '{job:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task Takeover_BySameWorker_TheOlderEpochsTokenIsRefused()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var old = await HostedChain.ClaimJobAsync(client, worker);
        await RequeueByLeaseExpiryAsync(hosted, old);
        var current = await HostedChain.ClaimJobAsync(client, worker);
        current.Epoch.ShouldBe(old.Epoch + 1);
        var artifact = await HostedChain.UploadAsync(client, storage, current, queued.ExecutionKey);

        // The new lease and epoch in every body, under the token of the epoch before.
        await ShouldRefuseEveryWriteAsync(hosted, current with { Token = old.Token }, queued, artifact);

        var alive = await HostedChain.HeartbeatAsync(client, current);
        alive.Status.ShouldBe(HttpStatusCode.OK, alive.Body.GetRawText());
    }

    [Fact]
    public async Task Claim_RepeatedWithTheSameKey_ReplaysTheLiveLease()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var key = RegistryApi.NewKey();
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker, key);
        var rows = await HostedChain.RunRowsAsync(hosted, queued.RunId);

        var replayed = await HostedChain.ClaimJobAsync(hosted.Client, worker, key);

        (replayed.JobId, replayed.LeaseId, replayed.Epoch).ShouldBe((held.JobId, held.LeaseId, held.Epoch));
        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(rows);
        var alive = await HostedChain.HeartbeatAsync(hosted.Client, replayed);
        alive.Status.ShouldBe(HttpStatusCode.OK, alive.Body.GetRawText());
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, worker)).ShouldBeNull();
    }

    [Fact]
    public async Task LostLease_OfASideEffectingJob_EndsItLost_AndItIsNotHandedOutAgain()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        var queued = await HostedChain.QueueAsync(hosted);
        var first = await HostedChain.AddWorkerAsync(hosted);
        var second = await HostedChain.AddWorkerAsync(hosted);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, first);
        var artifact = await HostedChain.UploadAsync(hosted.Client, storage, held, queued.ExecutionKey);
        await HostedChain.ExpireLeaseAsync(hosted, held.LeaseId);

        await SweepAsync(hosted);

        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select state from public.job where id = '{held.JobId:D}'")).ShouldBe("lost");
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, second)).ShouldBeNull();
        await ShouldRefuseEveryWriteAsync(hosted, held, queued, artifact);
    }

    private Task<HostedRunWorld> StartAsync(string database, RecordingObjectStorage storage) =>
        HostedRunWorld.StartAsync(
            fixture,
            hosts,
            HostedChain.Configuration(),
            database,
            services: services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(storage);
            });

    /// <summary>
    /// Every hosted job is side-effecting, so one that can be taken over is made by owner SQL; the lease then ends
    /// and the real sweep requeues the job.
    /// </summary>
    private static async Task RequeueByLeaseExpiryAsync(HostedRunWorld hosted, HeldHostedJob held)
    {
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            "begin; set local session_replication_role = replica; "
            + $"update public.job set side_effecting = false where id = '{held.JobId:D}'; commit;");
        await HostedChain.ExpireLeaseAsync(hosted, held.LeaseId);
        await SweepAsync(hosted);
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select state from public.job where id = '{held.JobId:D}'")).ShouldBe("queued");
    }

    private static Task<int> SweepAsync(HostedRunWorld hosted) =>
        JobLeaseWorld.OrgSweepHandler(hosted.World.Api.Services)
            .SweepOrganizationAsync(hosted.Org, TestContext.Current.CancellationToken);

    private static async Task ShouldRefuseEveryWriteAsync(
        HostedRunWorld hosted, HeldHostedJob held, QueuedHostedRun queued, Guid artifact)
    {
        var client = hosted.Client;
        var before = await HostedChain.RunRowsAsync(hosted, queued.RunId);
        foreach (var (call, what) in new (Func<Task<ApiAnswer>>, string)[]
        {
            (() => HostedChain.HeartbeatAsync(client, held), "heartbeat"),
            (() => HostedChain.EventsAsync(client, held, HostedChain.Event(held, queued.ExecutionKey)), "events"),
            (() => HostedChain.UploadUrlAsync(client, held, queued.ExecutionKey), "upload"),
            (() => HostedChain.CompleteAsync(client, held, artifact), "complete"),
            (() => HostedChain.FinalizeAsync(client, held), "finalize"),
            (() => HostedChain.RevisionAsync(client, held.Token, held.ProjectId, held.ScriptId), "revision"),
        })
        {
            HostedChain.ShouldBeRefused(await call(), HttpStatusCode.Conflict, "stale_lease", what);
        }

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(before);
    }
}
