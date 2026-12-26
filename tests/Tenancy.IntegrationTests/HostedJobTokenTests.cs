using System.Net;
using Evidgate.BuildingBlocks.ObjectStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The reach of a job token over the real routes: one job of one organization, one script revision, until the job or
/// the token ends, and only while its worker is not revoked.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedJobTokenTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task JobToken_OfOneJob_IsRefusedOnAnotherRunJobAndOrganization()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        await using var other = await StartAsync(database, storage);
        var first = await HostedChain.QueueAsync(hosted);
        var foreign = await HostedChain.QueueAsync(other);
        var sibling = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var mine = await HostedChain.ClaimJobAsync(client, worker);
        var theirs = await HostedChain.ClaimJobAsync(client, worker);
        var second = await HostedChain.ClaimJobAsync(client, worker);
        mine.JobId.ShouldBe(first.JobId);
        theirs.JobId.ShouldBe(foreign.JobId);
        second.JobId.ShouldBe(sibling.JobId);

        foreach (var (target, run) in new[] { (second, sibling), (theirs, foreign) })
        {
            var artifact = await HostedChain.UploadAsync(client, storage, target, run.ExecutionKey);
            var before = await HostedChain.RunRowsAsync(hosted, target.RunId);
            var crossed = target with { Token = mine.Token };

            ShouldBeHidden(await HostedChain.HeartbeatAsync(client, crossed), "heartbeat");
            ShouldBeHidden(
                await HostedChain.EventsAsync(client, crossed, HostedChain.Event(crossed, run.ExecutionKey)), "events");
            ShouldBeHidden(await HostedChain.UploadUrlAsync(client, crossed, run.ExecutionKey), "upload");
            ShouldBeHidden(await HostedChain.CompleteAsync(client, crossed, artifact), "complete");
            ShouldBeHidden(await HostedChain.FinalizeAsync(client, crossed), "finalize");

            (await HostedChain.RunRowsAsync(hosted, target.RunId)).ShouldBe(before);
            var own = await HostedChain.HeartbeatAsync(client, target);
            own.Status.ShouldBe(HttpStatusCode.OK, own.Body.GetRawText());
        }

        // The org header picks a tenant for members only: it cannot move a token out of its organization.
        var named = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/jobs/{theirs.JobId:D}/heartbeat",
            headers =>
            {
                HostedChain.Bearer(mine.Token)(headers);
                headers.Add("X-Evidgate-Org", other.Org.ToString("D"));
            },
            new { lease_id = theirs.LeaseId, epoch = theirs.Epoch });
        HostedChain.ShouldBeRefused(named, HttpStatusCode.NotFound, "not_found", "a foreign organization header");
    }

    [Fact]
    public async Task JobToken_ReadsOnlyTheScriptRevisionItsJobPins()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        await using var other = await StartAsync(database, storage);
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker);
        var sameProject = await hosted.Tests.SeedScriptAsync(hosted.World, approved: true, linkTestCase: false);
        var otherProject = await hosted.Tests.SeedOtherProjectAsync(hosted.World);
        var elsewhere = await hosted.Tests.SeedScriptAsync(
            hosted.World, approved: true, project: otherProject, linkTestCase: false);

        var own = await HostedChain.RevisionAsync(hosted.Client, held.Token, held.ProjectId, held.ScriptId);
        own.Status.ShouldBe(HttpStatusCode.OK, own.Body.GetRawText());
        own.Text("content_hash").ShouldBe(hosted.Script.Hash);

        foreach (var (project, script, what) in new[]
        {
            (held.ProjectId, sameProject.Script, "another script of the project"),
            (otherProject, elsewhere.Script, "another project"),
            (held.ProjectId, elsewhere.Script, "another project's script named under its own"),
            (other.Project, other.Script.Script, "another organization"),
        })
        {
            var refused = await HostedChain.RevisionAsync(hosted.Client, held.Token, project, script);
            refused.Status.ShouldBe(HttpStatusCode.NotFound, $"{what}: {refused.Body.GetRawText()}");
        }
    }

    [Fact]
    public async Task JobToken_CannotReadTheStoredAnswerOfAnotherJobOfTheSameWorker()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        var first = await HostedChain.QueueAsync(hosted);
        await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var mine = await HostedChain.ClaimJobAsync(client, worker);
        var other = await HostedChain.ClaimJobAsync(client, worker);
        var key = NewKey();
        var body = AgentWriteTests.UploadBody(
            mine.RunId, mine.ProducerId, first.ExecutionKey, 1, AgentWriteTests.TraceBody());
        Task<ApiAnswer> AskAsync(string token) =>
            client.SendAsync(HttpMethod.Post, "/v1/artifacts/upload-url", HostedChain.Bearer(token), body, key);

        var issued = await AskAsync(mine.Token);
        issued.Status.ShouldBe(HttpStatusCode.OK, issued.Body.GetRawText());
        (await AskAsync(mine.Token)).Id("artifact_id").ShouldBe(issued.Id("artifact_id"));

        HostedChain.ShouldBeRefused(
            await AskAsync(other.Token), HttpStatusCode.Conflict, "idempotency_conflict", "another job's key");
    }

    [Fact]
    public async Task JobToken_AfterTheJobFinished_WritesNothing()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        var storage = new RecordingObjectStorage();
        await using var hosted = await StartAsync(database, storage);
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var client = hosted.Client;
        var held = await HostedChain.ClaimJobAsync(client, worker);
        var artifact = await HostedChain.UploadAsync(client, storage, held, queued.ExecutionKey);
        var finished = await HostedChain.HeartbeatAsync(client, held, "finished");
        finished.Status.ShouldBe(HttpStatusCode.OK, finished.Body.GetRawText());
        var before = await HostedChain.RunRowsAsync(hosted, queued.RunId);

        HostedChain.ShouldBeRefused(
            await HostedChain.HeartbeatAsync(client, held, "running"),
            HttpStatusCode.Conflict,
            "job_finished",
            "heartbeat");
        ShouldBeStale(
            await HostedChain.EventsAsync(client, held, HostedChain.Event(held, queued.ExecutionKey)), "events");
        ShouldBeStale(await HostedChain.UploadUrlAsync(client, held, queued.ExecutionKey), "upload");
        ShouldBeStale(await HostedChain.CompleteAsync(client, held, artifact), "complete");
        ShouldBeStale(await HostedChain.FinalizeAsync(client, held), "finalize");
        ShouldBeStale(
            await HostedChain.RevisionAsync(client, held.Token, held.ProjectId, held.ScriptId), "revision");

        (await HostedChain.RunRowsAsync(hosted, queued.RunId)).ShouldBe(before);
    }

    [Fact]
    public async Task JobToken_PastItsLifetime_IsNotAccepted()
    {
        await using var database = await fixture.CreateDedicatedDatabaseAsync();
        await using var hosted = await StartAsync(database, new RecordingObjectStorage());
        var queued = await HostedChain.QueueAsync(hosted);
        var worker = await HostedChain.AddWorkerAsync(hosted);
        var held = await HostedChain.ClaimJobAsync(hosted.Client, worker);
        var executionEnd = await hosted.Fixture.ScalarAsync<DateTime>(
            hosted.Database, $"select execution_timeout_at from public.job where id = '{queued.JobId:D}'");
        held.TokenExpiresAt.UtcDateTime.ShouldBe(executionEnd.AddMinutes(5), TimeSpan.FromSeconds(1));

        var clock = new FakeTimeProvider(held.TokenExpiresAt.AddMinutes(10));
        await using var later = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database),
            TenancyApiFactory.Keys.Configuration,
            services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(clock);
            });
        using var laterClient = later.CreateClient();

        var expired = await HostedChain.HeartbeatAsync(laterClient, held);
        HostedChain.ShouldBeRefused(expired, HttpStatusCode.Unauthorized, "unauthenticated", "an expired token");
        var live = await HostedChain.HeartbeatAsync(hosted.Client, held);
        live.Status.ShouldBe(HttpStatusCode.OK, live.Body.GetRawText());
    }

    [Fact]
    public async Task Tokens_OfARevokedWorker_AreRefusedOnTheNextCall()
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
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"update public.hosted_worker set state = 'revoked', revoked_at = now() where id = '{worker.Id:D}'");
        var before = await HostedChain.RunRowsAsync(hosted, queued.RunId);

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

    private static void ShouldBeHidden(ApiAnswer answer, string what) =>
        HostedChain.ShouldBeRefused(answer, HttpStatusCode.NotFound, "not_found", what);

    private static void ShouldBeStale(ApiAnswer answer, string what) =>
        HostedChain.ShouldBeRefused(answer, HttpStatusCode.Conflict, "stale_lease", what);
}
