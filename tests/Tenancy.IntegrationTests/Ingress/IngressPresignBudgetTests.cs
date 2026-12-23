using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Upload-URL budgets: caller share before org budget, no row for a refused presign, only reads and
/// presigns bounded. Per-project ingest quota answers stay those of
/// <c>IngestQuotaTests.IngestEvents_QuotaBlock_Returns429QuotaExceededWithRetryAfter</c> (IngestQuotaTests.cs:79).</summary>
[Trait("Category", "Docker")]
public sealed class IngressPresignBudgetTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task PresignFlood_IsBoundedByCallerShareThenOrgBudget_AndMintsNoRowWhenRefused()
    {
        await using var scene = await IngressAbuseScene.StartAsync(
            fixture, new IngressBudgets(OrgPresign: 3, CallerPresign: 2));
        var orgA = await scene.CreateOrgAsync(projects: 2);
        var orgB = await scene.CreateOrgAsync();
        var runA0 = await scene.PrepareUploadAsync(orgA, 0);
        var runA1 = await scene.PrepareUploadAsync(orgA, 1);
        var runB0 = await scene.PrepareUploadAsync(orgB, 0);
        var tokenA0 = await scene.BearerAsync(orgA, 0);
        var tokenA1 = await scene.BearerAsync(orgA, 1);
        var tokenB = await scene.BearerAsync(orgB, 0);

        // Project token 0 gets its two permits; the next two are refused by its share, not the org's budget.
        (await IngressAbuseScene.UploadUrlAsync(tokenA0, runA0, 0)).Status.ShouldBe(HttpStatusCode.OK);
        (await IngressAbuseScene.UploadUrlAsync(tokenA0, runA0, 1)).Status.ShouldBe(HttpStatusCode.OK);
        scene.ShouldBeRateLimited(
            await IngressAbuseScene.UploadUrlAsync(tokenA0, runA0, 2),
            scene.Forbidden(orgA.Id, orgA.Owner, orgA.Projects[0], orgA.Projects[1], orgB.Id));
        scene.ShouldBeRateLimited(
            await IngressAbuseScene.UploadUrlAsync(tokenA0, runA0, 3),
            scene.Forbidden(orgA.Id, orgA.Owner, orgA.Projects[0], orgA.Projects[1]));
        (await scene.PendingArtifactsAsync(orgA.Id)).ShouldBe(2);

        // Project token 1 has its own share: admitted once into the org's last permit, then the org refuses it.
        (await IngressAbuseScene.UploadUrlAsync(tokenA1, runA1, 0)).Status.ShouldBe(HttpStatusCode.OK);
        scene.ShouldBeRateLimited(
            await IngressAbuseScene.UploadUrlAsync(tokenA1, runA1, 1),
            scene.Forbidden(orgA.Id, orgA.Owner, orgA.Projects[0], orgA.Projects[1]));
        (await scene.PendingArtifactsAsync(orgA.Id)).ShouldBe(3);

        // Another org's budget is untouched by A's exhaustion.
        (await IngressAbuseScene.UploadUrlAsync(tokenB, runB0, 0)).Status.ShouldBe(HttpStatusCode.OK);
        (await IngressAbuseScene.UploadUrlAsync(tokenB, runB0, 1)).Status.ShouldBe(HttpStatusCode.OK);
        (await scene.PendingArtifactsAsync(orgB.Id)).ShouldBe(2);
    }

    [Fact]
    public async Task WritesThatAreNeitherReadsNorPresigns_AreNotLimitedByTheseBudgets()
    {
        await using var scene = await IngressAbuseScene.StartAsync(
            fixture, new IngressBudgets(OrgRead: 3, OrgPresign: 1, CallerPresign: 1));
        var orgA = await scene.CreateOrgAsync();
        var uploadRun = await scene.PrepareUploadAsync(orgA, 0);
        var eventsRun = await scene.SeedRunAsync(orgA, 0, running: true);
        var uploadToken = await scene.BearerAsync(orgA, 0);
        var eventsToken = await scene.BearerAsync(orgA, 0);

        for (var i = 0; i < 3; i++)
        {
            (await scene.ListProjectsAsync(orgA.Id, orgA.Owner)).Status.ShouldBe(HttpStatusCode.OK);
        }

        scene.ShouldBeRateLimited(
            await scene.ListProjectsAsync(orgA.Id, orgA.Owner), scene.Forbidden(orgA.Id, orgA.Owner));

        (await IngressAbuseScene.UploadUrlAsync(uploadToken, uploadRun, 0)).Status.ShouldBe(HttpStatusCode.OK);
        scene.ShouldBeRateLimited(
            await IngressAbuseScene.UploadUrlAsync(uploadToken, uploadRun, 1), scene.Forbidden(orgA.Id));

        // Reads and presigns are exhausted; an event batch write on the same org is still admitted and stored.
        for (var i = 0; i < 3; i++)
        {
            var answer = await IngressAbuseScene.EventAsync(eventsToken, eventsRun, i);
            answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        }

        (await scene.EventRowsAsync(orgA.Id, eventsRun.RunId)).ShouldBe(3);
    }
}
