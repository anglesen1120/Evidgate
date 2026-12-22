// The sweeper's first part rejects uploads that can no longer finish: a pending_upload or uploaded row older than
// 24 hours becomes rejected with failure_code upload_expired, is audited once with reason upload_expired, and its
// staging object is deleted best effort. A younger upload, or one a completion holds, is left to it.
using Evidgate.Modules.Evidence.Domain;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperStaleUploadTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    [Theory]
    [InlineData(ArtifactState.PendingUpload)]
    [InlineData(ArtifactState.Uploaded)]
    public async Task Sweep_StaleUpload_RejectsAsUploadExpiredWithAuditAndStagingObjectGone(string state)
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var stale = await world.SeedAsync(state, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(25), storeObject: false);
        await world.PutAsync(world.StagingKey(stale.ArtifactId), "partial"u8.ToArray());

        await world.RunAsync();

        (await world.RowAsync(stale.ArtifactId)).ShouldBe((ArtifactState.Rejected, ArtifactFailureCode.UploadExpired));
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.sweep_rejected|artifact|{stale.ArtifactId:D}|system/system|upload_expired"]);
        (await world.ObjectExistsAsync(world.StagingKey(stale.ArtifactId))).ShouldBeFalse(
            "the staging object of a rejected upload is deleted best effort");
        world.Spy.KeysOf("delete").ShouldContain(world.StagingKey(stale.ArtifactId));
    }

    [Fact]
    public async Task Sweep_YoungerUpload_IsUntouched()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready);
        var younger = await world.SeedAsync(
            ArtifactState.PendingUpload, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(23), storeObject: false);
        await world.PutAsync(world.StagingKey(younger.ArtifactId), "partial"u8.ToArray());

        await world.RunAsync();

        (await world.RowAsync(younger.ArtifactId)).ShouldBe((ArtifactState.PendingUpload, (string?)null));
        (await world.ObjectExistsAsync(world.StagingKey(younger.ArtifactId))).ShouldBeTrue();
        (await world.AuditsAsync()).ShouldBeEmpty("an upload still inside its window is not a sweep decision");
    }

    [Fact]
    public async Task Sweep_CompletionHoldingTheRow_IsSkippedAndTheCompletionWins()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready);
        var stale = await world.SeedAsync(
            ArtifactState.PendingUpload, createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(25), storeObject: false);
        var finalKey = world.FinalKey(stale.ArtifactId);
        await world.PutAsync(finalKey, "final"u8.ToArray());

        await using var connection = await fixture.OpenSuperuserAsync(world.Database);
        await using var completion = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var lockRow = new NpgsqlCommand(
            "update public.artifact set state = 'ready', object_key = @key where id = @id", connection, completion))
        {
            lockRow.Parameters.AddWithValue("key", finalKey);
            lockRow.Parameters.AddWithValue("id", stale.ArtifactId);
            (await lockRow.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
        }

        await world.RunAsync();

        (await world.RowAsync(stale.ArtifactId)).ShouldBe(
            (ArtifactState.PendingUpload, (string?)null), "a row a completion holds is not rejected by the sweep");
        (await world.AuditsAsync()).ShouldBeEmpty();

        await completion.CommitAsync(TestContext.Current.CancellationToken);
        (await world.RowAsync(stale.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        (await world.ObjectExistsAsync(finalKey)).ShouldBeTrue("the winning completion keeps its object");
    }

    [Fact]
    public async Task Sweep_CompletionCommittedFirst_LeavesReadyRow()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready);
        var ready = await world.SeedAsync(
            ArtifactState.Ready,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(25));

        await world.RunAsync();

        (await world.RowAsync(ready.ArtifactId)).ShouldBe((ArtifactState.Ready, (string?)null));
        world.Spy.KeysOf("delete").ShouldNotContain(ready.ObjectKey);
    }

    [Theory]
    [InlineData(23, 59, 59, false)]
    [InlineData(24, 0, 1, true)]
    public async Task Sweep_UploadAgeBoundary_IsTwentyFourHours(
        int hours, int minutes, int seconds, bool expired)
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var upload = await world.SeedAsync(
            ArtifactState.PendingUpload,
            createdAt: world.Clock.GetUtcNow() - new TimeSpan(hours, minutes, seconds),
            storeObject: false);

        await world.RunAsync();

        if (expired)
        {
            (await world.RowAsync(upload.ArtifactId)).ShouldBe(
                (ArtifactState.Rejected, ArtifactFailureCode.UploadExpired));
            (await world.AuditsAsync()).ShouldBe(
                [$"artifact.sweep_rejected|artifact|{upload.ArtifactId:D}|system/system|upload_expired"]);
        }
        else
        {
            (await world.RowAsync(upload.ArtifactId)).ShouldBe((ArtifactState.PendingUpload, (string?)null));
            (await world.AuditsAsync()).ShouldBeEmpty();
        }
    }
}
