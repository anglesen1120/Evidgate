using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The platform's stop switch against the real claim, heartbeat, finalize and request routes and the lease sweep on
/// PostgreSQL. The worker here is synthetic: it proves what the server does, not that a guest is destroyed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedStopTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stop_WithTwoJobsRunningAndFiveQueued_EndsTheRunningOnes_AndStartsNothingUntilOpened()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await HostedRunWorld.StartAsync(
            fixture,
            hosts,
            HostedChain.Configuration(),
            database,
            services: services =>
            {
                services.RemoveAll<IObjectStorage>();
                services.AddSingleton<IObjectStorage>(storage);
            });
        var client = hosted.Client;
        var queued = new Dictionary<Guid, QueuedHostedRun>();
        for (var index = 0; index < 7; index++)
        {
            var run = await HostedChain.QueueAsync(hosted);
            queued.Add(run.JobId, run);
        }

        var workers = new[]
        {
            await HostedChain.AddWorkerAsync(hosted), await HostedChain.AddWorkerAsync(hosted),
            await HostedChain.AddWorkerAsync(hosted),
        };
        var firstKey = Guid.CreateVersion7().ToString();
        var first = await HostedChain.ClaimJobAsync(client, workers[0], firstKey);
        var second = await HostedChain.ClaimJobAsync(client, workers[1]);
        foreach (var held in (HeldHostedJob[])[first, second])
        {
            (await HostedChain.HeartbeatAsync(client, held, "running")).Status.ShouldBe(HttpStatusCode.OK);
        }

        var artifact = await HostedChain.UploadAsync(client, storage, first, queued[first.JobId].ExecutionKey);
        (await HostedChain.CompleteAsync(client, first, artifact)).Status.ShouldBe(HttpStatusCode.OK);
        (await HostedChain.EventsAsync(client, first, HostedChain.Event(first, queued[first.JobId].ExecutionKey)))
            .Status.ShouldBe(HttpStatusCode.OK);
        var operatorSession = await HostedSwitch.SignInAsync(hosted);

        await HostedSwitch.SetAsync(hosted, operatorSession, open: false);

        HostedChain.HeldOf(await HostedChain.ClaimAsync(client, workers[2])).ShouldBeNull();
        // Nor is a lease already held under its claim key handed out again.
        HostedChain.HeldOf(await HostedChain.ClaimAsync(client, workers[0], firstKey)).ShouldBeNull();
        var refused = await hosted.CreateAsync();
        HostedChain.ShouldBeRefused(refused, HttpStatusCode.Conflict, "hosted_admission_disabled", "new request");

        // Sent before the holder's next heartbeat: kept, as for any job that is about to be canceled.
        (await HostedChain.EventsAsync(client, second, HostedChain.Event(second, queued[second.JobId].ExecutionKey)))
            .Status.ShouldBe(HttpStatusCode.OK);
        HostedChain.ShouldBeRefused(
            await HostedChain.FinalizeAsync(client, second), HttpStatusCode.Conflict, "stale_lease", "finalize");

        foreach (var held in (HeldHostedJob[])[first, second])
        {
            var beat = await HostedChain.HeartbeatAsync(client, held, "running");
            beat.Status.ShouldBe(HttpStatusCode.OK, beat.Body.GetRawText());
            beat.Text("state").ShouldBe("canceled");
            beat.Text("reason").ShouldBe("hosted_stopped");
            HostedChain.ShouldBeRefused(
                await HostedChain.HeartbeatAsync(client, held), HttpStatusCode.Conflict, "job_finished", "next beat");

            var detail = await HostedRunWorld.GetRunAsync(hosted, held.RunId);
            detail.GetProperty("state").GetString().ShouldBe("canceled");
            (await hosted.Fixture.ScalarAsync<long>(
                database, $"select count(*) from public.event where run_id = '{held.RunId:D}'")).ShouldBe(1);
            (await hosted.Fixture.ScalarAsync<string>(
                database,
                $"select metadata->>'reason' from public.audit_log where action = 'job.cancel' and object_id = '{held.JobId:D}'"))
                .ShouldBe("hosted_stopped");
        }

        (await hosted.Fixture.ScalarAsync<string>(
            database, $"select state from public.artifact where id = '{artifact:D}'")).ShouldBe("ready");
        (await LiveHostedLeasesAsync(hosted)).ShouldBe(0);
        (await JobStatesAsync(hosted)).ShouldBe("canceled=2,queued=5");

        await HostedSwitch.SetAsync(hosted, operatorSession, open: true);
        var next = await HostedChain.ClaimJobAsync(client, workers[2]);
        next.JobId.ShouldNotBe(first.JobId);
        next.JobId.ShouldNotBe(second.JobId);
    }

    [Fact]
    public async Task Stop_ThenTheLeaseOfASilentWorkerExpires_CancelsTheRunInsteadOfQueueingItAgain()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker);
        var operatorSession = await HostedSwitch.SignInAsync(hosted);
        await HostedSwitch.SetAsync(hosted, operatorSession, open: false);
        await HostedChain.ExpireLeaseAsync(hosted, held.LeaseId);

        await JobLeaseWorld.OrgSweepHandler(hosted.World.Api.Services)
            .HandleAsync(new("stop-test"), hosted.Org, Token);

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldContain("run=canceled");
        (await JobStatesAsync(hosted)).ShouldBe("canceled=1");
        (await LiveHostedLeasesAsync(hosted)).ShouldBe(0);
        (await hosted.Fixture.ScalarAsync<string>(
            database,
            $"select outcome from public.job_lease where id = '{held.LeaseId:D}'")).ShouldBe("released");
        (await hosted.Fixture.ScalarAsync<string>(
            database,
            $"select metadata->>'reason' from public.audit_log where action = 'job.cancel' and object_id = '{held.JobId:D}'"))
            .ShouldBe("hosted_stopped");
        await HostedSwitch.SetAsync(hosted, operatorSession, open: true);
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, worker)).ShouldBeNull();
    }

    [Fact]
    public async Task Stop_AfterTheRunAlreadyEnded_TellsTheHolderItsJobIsOver()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        var client = hosted.Client;
        await HostedChain.QueueAsync(hosted);
        var second = await HostedChain.QueueAsync(hosted);
        var canceled = await HostedChain.ClaimJobAsync(client, await HostedChain.AddWorkerAsync(hosted));
        var reported = await HostedChain.ClaimJobAsync(client, await HostedChain.AddWorkerAsync(hosted));
        var executionKey = reported.JobId == second.JobId
            ? second.ExecutionKey
            : await hosted.Fixture.ScalarAsync<string>(
                database, $"select execution_key from public.planned_execution where run_id = '{reported.RunId:D}'");

        // One run its customer canceled, one whose report is in and reconciled while its job is still held.
        var cancel = await client.SendAsync(
            HttpMethod.Post, $"/v1/runs/{canceled.RunId:D}/cancel", hosted.Admin, new { reason = "stop" }, NewKey());
        cancel.Status.ShouldBe(HttpStatusCode.Accepted, cancel.Body.GetRawText());
        (await HostedChain.EventsAsync(client, reported, HostedChain.Event(reported, executionKey)))
            .Status.ShouldBe(HttpStatusCode.OK);
        var finalizeKey = NewKey();
        (await HostedChain.FinalizeAsync(client, reported, key: finalizeKey)).Status.ShouldBe(HttpStatusCode.Accepted);
        await SuiteCoverageProducerTests.ReconcileAsync(hosted.World.Api.Services, hosted.Org, reported.RunId);
        var ended = (await HostedRunWorld.GetRunAsync(hosted, reported.RunId)).GetProperty("state").GetString();
        ended.ShouldBeOneOf("complete", "incomplete");

        await HostedSwitch.SetAsync(hosted, await HostedSwitch.SignInAsync(hosted), open: false);

        HostedChain.ShouldBeRefused(
            await HostedChain.HeartbeatAsync(client, canceled, "finished"),
            HttpStatusCode.Conflict,
            "job_finished",
            "heartbeat of a canceled run");
        // A repeat of an accepted report answers as it did; a new one is refused, never a server error.
        (await HostedChain.FinalizeAsync(client, reported, key: finalizeKey)).Status.ShouldBe(HttpStatusCode.Accepted);
        HostedChain.ShouldBeRefused(
            await HostedChain.FinalizeAsync(client, reported), HttpStatusCode.Conflict, "stale_lease", "new finalize");
        var beat = await HostedChain.HeartbeatAsync(client, reported, "finished");
        beat.Status.ShouldBe(HttpStatusCode.OK, beat.Body.GetRawText());
        beat.Text("state").ShouldBe("canceled");
        beat.Text("reason").ShouldBe("hosted_stopped");
        HostedChain.ShouldBeRefused(
            await HostedChain.HeartbeatAsync(client, reported, "finished"),
            HttpStatusCode.Conflict,
            "job_finished",
            "repeated report");
        (await HostedRunWorld.GetRunAsync(hosted, reported.RunId)).GetProperty("state").GetString().ShouldBe(ended);
    }

    [Fact]
    public async Task SwitchNeverSetOrUnreadable_StartsNothing()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        await hosted.Fixture.ExecuteAsync(database, "delete from public.hosted_execution_switch");

        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, worker)).ShouldBeNull();
        HostedChain.ShouldBeRefused(
            await hosted.CreateAsync(), HttpStatusCode.Conflict, "hosted_admission_disabled", "no switch row");

        await HostedRunWorld.OpenSwitchAsync(fixture, database);
        await hosted.Fixture.ExecuteAsync(
            database, "revoke execute on function evidgate_resolve.hosted_execution_open() from evidgate_app");
        (await HostedChain.ClaimAsync(hosted.Client, worker)).Status.ShouldBe(HttpStatusCode.InternalServerError);
        (await hosted.CreateAsync()).Status.ShouldBe(HttpStatusCode.InternalServerError);
        (await LiveHostedLeasesAsync(hosted)).ShouldBe(0);
        (await JobStatesAsync(hosted)).ShouldBe("queued=1");
    }

    [Fact]
    public async Task Stop_WhileAClaimIsInFlight_CommitsAfterIt_AndTheStartedJobIsCanceled()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var operatorSession = await HostedSwitch.SignInAsync(hosted);
        await using var holder = await fixture.OpenSuperuserAsync(database);
        await using var operatorConnection = await fixture.OpenSuperuserAsync(database);
        await using (var lockSlots = holder.CreateCommand())
        {
            lockSlots.CommandText = $"select pg_advisory_lock(7425, hashtext('{hosted.Org:D}'))";
            await lockSlots.ExecuteNonQueryAsync(Token);
        }

        // The claim has read the switch open and waits for the organization's slot lock.
        var claim = HostedChain.ClaimAsync(hosted.Client, worker);
        await HostedSwitch.WaitForWaiterAsync(hosted, switchLock: false, claim);
        var stop = HostedSwitch.SetAsync(operatorConnection, operatorSession, open: false);
        await HostedSwitch.WaitForWaiterAsync(hosted, switchLock: true, stop);
        stop.IsCompleted.ShouldBeFalse("the stop waits for the claim in flight");
        await using (var unlock = holder.CreateCommand())
        {
            unlock.CommandText = "select pg_advisory_unlock_all()";
            await unlock.ExecuteNonQueryAsync(Token);
        }

        var held = HostedChain.HeldOf(await claim).ShouldNotBeNull();
        await stop;
        var beat = await HostedChain.HeartbeatAsync(hosted.Client, held);
        beat.Text("state").ShouldBe("canceled", beat.Body.GetRawText());
    }

    [Fact]
    public async Task Claim_WhileAStopIsCommitting_WaitsForIt_AndStartsNothing()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration(), database);
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var operatorSession = await HostedSwitch.SignInAsync(hosted);
        await using var operatorConnection = await fixture.OpenSuperuserAsync(database);
        await using var stop = await operatorConnection.BeginTransactionAsync(Token);
        await HostedSwitch.SetAsync(operatorConnection, operatorSession, open: false);

        var claim = HostedChain.ClaimAsync(hosted.Client, worker);
        await HostedSwitch.WaitForWaiterAsync(hosted, switchLock: true, claim);
        claim.IsCompleted.ShouldBeFalse("the claim waits for the stop");
        await stop.CommitAsync(Token);

        HostedChain.HeldOf(await claim).ShouldBeNull();
        (await JobStatesAsync(hosted)).ShouldBe("queued=1");
    }

    private static Task<long> LiveHostedLeasesAsync(HostedRunWorld hosted) =>
        hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            "select count(*) from public.job_lease where hosted_worker_id is not null and outcome = 'active'");

    private static Task<string> JobStatesAsync(HostedRunWorld hosted) =>
        hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"""
             select string_agg(state || '=' || jobs, ',' order by state)
               from (select state, count(*) as jobs from public.job where org_id = '{hosted.Org:D}' group by state) s
             """);
}
