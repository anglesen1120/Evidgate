using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The edges of the hosted claim over the real routes: where a job token and its worker stop, an epoch in a body that
/// the token does not hold, and a claim key that is unusable, shared, raced or sent again after things changed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedClaimBoundaryTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task JobToken_AtTheEndOfItsLifetime_IsAcceptedOnlyWithinTheClockSkew()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker);
        var expiry = DateTimeOffset.FromUnixTimeSeconds(held.TokenExpiresAt.ToUnixTimeSeconds());
        var clock = new FakeTimeProvider(expiry.AddSeconds(29));
        await using var late = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database),
            TenancyApiFactory.Keys.Configuration,
            services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });
        using var client = late.CreateClient();

        var within = await HostedChain.HeartbeatAsync(client, held);
        within.Status.ShouldBe(HttpStatusCode.OK, within.Body.GetRawText());

        clock.SetUtcNow(expiry.AddSeconds(31));
        HostedChain.ShouldBeRefused(
            await HostedChain.HeartbeatAsync(client, held), HttpStatusCode.Unauthorized, "unauthenticated", "past exp");
    }

    [Fact]
    public async Task Tokens_OfAWorkerThatExpiredMidJob_AreRefusedOnTheNextCall()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var held = await HostedChain.ClaimJobAsync(client, worker);
        var artifact = await HostedChain.UploadAsync(client, storage, held, queued.ExecutionKey);
        var alive = await HostedChain.HeartbeatAsync(client, held);
        alive.Status.ShouldBe(HttpStatusCode.OK, alive.Body.GetRawText());
        var before = await HostedChain.RunRowsAsync(hosted, queued.RunId);

        // The row guard keeps a worker's lifetime fixed, so the superuser lifts it for the one update.
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            "begin; set local session_replication_role = replica; update public.hosted_worker "
            + "set created_at = now() - interval '2 hours', expires_at = now() - interval '1 hour' "
            + $"where id = '{worker.Id:D}'; commit;");

        foreach (var (call, what) in new (Func<Task<ApiAnswer>>, string)[]
        {
            (() => HostedChain.HeartbeatAsync(client, held), "heartbeat"),
            (() => HostedChain.EventsAsync(client, held, HostedChain.Event(held, queued.ExecutionKey)), "events"),
            (() => HostedChain.UploadUrlAsync(client, held, queued.ExecutionKey), "upload"),
            (() => HostedChain.CompleteAsync(client, held, artifact), "complete"),
            (() => HostedChain.FinalizeAsync(client, held), "finalize"),
            (() => HostedChain.RevisionAsync(client, held.Token, held.ProjectId, held.ScriptId), "revision"),
            (() => HostedChain.ClaimAsync(client, worker), "claim"),
        })
        {
            HostedChain.ShouldBeRefused(await call(), HttpStatusCode.Unauthorized, "unauthenticated", what);
        }

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(before);
    }

    [Fact]
    public async Task Writes_NamingAnEpochTheCurrentTokenDoesNotHold_AreRefused_EvenOneTheWorkerHeldBefore()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var old = await HostedChain.ClaimJobAsync(client, worker);

        // Every hosted job is side-effecting, so one that can be taken over is made by owner SQL.
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            "begin; set local session_replication_role = replica; "
            + $"update public.job set side_effecting = false where id = '{old.JobId:D}'; commit;");
        await HostedChain.ExpireLeaseAsync(hosted, old.LeaseId);
        await JobLeaseWorld.OrgSweepHandler(hosted.World.Api.Services)
            .SweepOrganizationAsync(hosted.Org, TestContext.Current.CancellationToken);
        var current = await HostedChain.ClaimJobAsync(client, worker);
        current.Epoch.ShouldBe(old.Epoch + 1);
        var before = await HostedChain.RunRowsAsync(hosted, queued.RunId);

        foreach (var epoch in new[] { old.Epoch, current.Epoch + 1 })
        {
            var claimed = current with { Epoch = epoch };
            HostedChain.ShouldBeRefused(
                await HostedChain.EventsAsync(client, claimed, HostedChain.Event(claimed, queued.ExecutionKey)),
                HttpStatusCode.UnprocessableEntity,
                "event_invalid",
                $"events naming epoch {epoch}");
            HostedChain.ShouldBeRefused(
                await HostedChain.HeartbeatAsync(client, claimed),
                HttpStatusCode.Conflict,
                "stale_lease",
                $"heartbeat naming epoch {epoch}");
        }

        // The old lease id under the current epoch names no lease this token holds either.
        HostedChain.ShouldBeRefused(
            await HostedChain.HeartbeatAsync(client, current with { LeaseId = old.LeaseId }),
            HttpStatusCode.Conflict,
            "stale_lease",
            "heartbeat naming the ended lease");
        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(before);

        var accepted = await HostedChain.EventsAsync(client, current, HostedChain.Event(current, queued.ExecutionKey));
        accepted.Status.ShouldBe(HttpStatusCode.OK, accepted.Body.GetRawText());
    }

    [Fact]
    public async Task Claim_AdmissionSwitchedOffBeforeAReplay_AnswersNoJob_AndTheHeldJobGoesOn()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var key = RegistryApi.NewKey();
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker, key);
        var rows = await HostedChain.RunRowsAsync(hosted, queued.RunId);
        await using var off = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database), TenancyApiFactory.Keys.Configuration);
        using var offClient = off.CreateClient();

        HostedChain.HeldOf(await HostedChain.ClaimAsync(offClient, worker, key)).ShouldBeNull();

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(rows);
        var alive = await HostedChain.HeartbeatAsync(offClient, held);
        alive.Status.ShouldBe(HttpStatusCode.OK, alive.Body.GetRawText());
        (await HostedChain.ClaimJobAsync(hosted.Client, worker, key)).LeaseId.ShouldBe(held.LeaseId);
    }

    [Fact]
    public async Task Claim_WithAnUnusableKey_Is400_AndTheLongestUsableKeyIsReplayed()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);

        foreach (var (key, what) in new[] { (null, "no key"), (new string('k', 129), "129 characters") })
        {
            var refused = await hosted.Client.SendAsync(
                HttpMethod.Post,
                "/v1/hosted-workers/jobs/claim",
                HostedChain.Bearer(worker.Token),
                body: null,
                idempotencyKey: key);
            refused.Status.ShouldBe(HttpStatusCode.BadRequest, $"{what}: {refused.Body.GetRawText()}");
            refused.ErrorMessage.ShouldNotBeNull().ShouldContain("Idempotency-Key", customMessage: what);
        }

        (await LeasesAsync(hosted)).ShouldBe(0);
        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldContain("jobs=queued/0");

        var longest = new string('k', 128);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker, longest);
        (await HostedChain.ClaimJobAsync(hosted.Client, worker, longest)).LeaseId.ShouldBe(held.LeaseId);
    }

    [Fact]
    public async Task Claim_TheSameKeyFromTwoWorkers_IsTwoClaims_AndEachReplaysItsOwn()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        await HostedChain.QueueAsync(hosted);
        await HostedChain.QueueAsync(hosted);
        var first = await HostedChain.AddWorkerAsync(hosted);
        var second = await HostedChain.AddWorkerAsync(hosted);
        var key = RegistryApi.NewKey();

        var mine = await HostedChain.ClaimJobAsync(hosted.Client, first, key);
        var theirs = await HostedChain.ClaimJobAsync(hosted.Client, second, key);

        theirs.JobId.ShouldNotBe(mine.JobId);
        (await HostedChain.ClaimJobAsync(hosted.Client, first, key)).LeaseId.ShouldBe(mine.LeaseId);
        (await HostedChain.ClaimJobAsync(hosted.Client, second, key)).LeaseId.ShouldBe(theirs.LeaseId);
        (await LeasesAsync(hosted)).ShouldBe(2);
    }

    [Fact]
    public async Task Claim_ManyAtOnceUnderOneKey_LeasesOneJob_AndNobodyGetsAnError()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        foreach (var _ in Enumerable.Range(0, 3))
        {
            await HostedChain.QueueAsync(hosted);
        }

        var worker = await HostedChain.AddWorkerAsync(hosted);
        var key = RegistryApi.NewKey();

        var answers = await Task.WhenAll(
            Enumerable.Range(0, 20).Select(_ => HostedChain.ClaimAsync(hosted.Client, worker, key)));

        // HeldOf asserts 200; a request that lost the race may answer no job.
        var leases = answers.Select(HostedChain.HeldOf).OfType<HeldHostedJob>().Select(held => held.LeaseId);
        var only = leases.Distinct().ShouldHaveSingleItem();
        (await LeasesAsync(hosted)).ShouldBe(1);
        (await HostedChain.ClaimJobAsync(hosted.Client, worker, key)).LeaseId.ShouldBe(only);
    }

    [Fact]
    public async Task Claim_UnderTheKeyOfALapsedLease_AnswersNoJob_AndANewKeyTakesTheNextOne()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var key = RegistryApi.NewKey();
        var lapsed = await HostedChain.ClaimJobAsync(hosted.Client, worker, key);
        await HostedChain.ExpireLeaseAsync(hosted, lapsed.LeaseId);
        var next = await HostedChain.QueueAsync(hosted);

        // Not swept yet, so the key still has its one active row and the unique index refuses a second.
        HostedChain.HeldOf(await HostedChain.ClaimAsync(hosted.Client, worker, key)).ShouldBeNull();

        (await LeasesAsync(hosted)).ShouldBe(1);
        (await HostedChain.RunRowsAsync(hosted, next.RunId)).ShouldContain("jobs=queued/0");
        (await HostedChain.ClaimJobAsync(hosted.Client, worker)).JobId.ShouldBe(next.JobId);
    }

    private static Task<long> LeasesAsync(HostedRunWorld hosted) =>
        hosted.Fixture.ScalarAsync<long>(hosted.Database, "select count(*) from public.job_lease");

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
}
