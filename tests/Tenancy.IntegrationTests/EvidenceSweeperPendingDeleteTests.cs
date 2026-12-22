// The sweeper re-drives pending_delete rows the retention job left behind: a row marked more than an hour ago is
// finished (object deleted, HEAD confirms absence, row deleted with one audit), while a younger row stays for the
// retention job. A refused delete leaves the row pending; a later sweep converges with one audit row.
using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class EvidenceSweeperPendingDeleteTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    [Theory]
    [InlineData(null)]
    [InlineData(ArtifactFailureCode.SecretRejected)]
    public async Task Sweep_StuckPendingDelete_IsFinishedAndKeepsFailureCode(string? failureCode)
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var stuck = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(4),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(2),
            failureCode: failureCode);

        await world.RunAsync();

        (await world.ObjectExistsAsync(stuck.ObjectKey)).ShouldBeFalse();
        (await world.RowAsync(stuck.ArtifactId)).ShouldBe((ArtifactState.Deleted, failureCode));
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.object_deleted|artifact|{stuck.ArtifactId:D}|system/system|"]);
    }

    [Fact]
    public async Task Sweep_YoungPendingDelete_IsLeftAlone()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready);
        var young = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromMinutes(50),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromMinutes(30));
        world.Age(young.ObjectKey, world.Clock.GetUtcNow() - TimeSpan.FromHours(72));

        await world.RunAsync();

        (await world.RowAsync(young.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
        (await world.ObjectExistsAsync(young.ObjectKey)).ShouldBeTrue("younger than an hour belongs to the retention job");
        (await world.AuditsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Sweep_DeleteRefused_LeavesPendingAndRetryConverges()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var stuck = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(4),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(2));
        world.Spy.Fault = (op, key) => op == "delete" && key == stuck.ObjectKey
            ? EvidenceSweeperStorageSpy.Refusal("delete")
            : null;

        await world.RunAsync();

        (await world.RowAsync(stuck.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
        (await world.ObjectExistsAsync(stuck.ObjectKey)).ShouldBeTrue();
        (await world.AuditsAsync()).ShouldBeEmpty("a refused delete records nothing");

        world.Spy.Fault = null;
        await world.RunAsync();

        (await world.RowAsync(stuck.ArtifactId)).ShouldBe((ArtifactState.Deleted, (string?)null));
        (await world.ObjectExistsAsync(stuck.ObjectKey)).ShouldBeFalse();
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.object_deleted|artifact|{stuck.ArtifactId:D}|system/system|"],
            "the retry converges and audits the deletion once");
    }

    [Theory]
    [InlineData(59, 59, false)]
    [InlineData(60, 1, true)]
    public async Task Sweep_StuckDeletionBoundary_IsOneHour(int minutes, int seconds, bool finished)
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        await world.SeedAsync(ArtifactState.Ready, createdAt: world.Clock.GetUtcNow() + TimeSpan.FromHours(1));
        var row = await world.SeedAsync(
            ArtifactState.PendingDelete,
            createdAt: world.Clock.GetUtcNow() - TimeSpan.FromHours(4),
            updatedAt: world.Clock.GetUtcNow() - TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(seconds));

        await world.RunAsync();

        if (finished)
        {
            (await world.RowAsync(row.ArtifactId)).ShouldBe((ArtifactState.Deleted, (string?)null));
            (await world.ObjectExistsAsync(row.ObjectKey)).ShouldBeFalse();
            (await world.AuditsAsync()).ShouldBe(
                [$"artifact.object_deleted|artifact|{row.ArtifactId:D}|system/system|"]);
        }
        else
        {
            (await world.RowAsync(row.ArtifactId)).ShouldBe((ArtifactState.PendingDelete, (string?)null));
            (await world.ObjectExistsAsync(row.ObjectKey)).ShouldBeTrue();
            (await world.AuditsAsync()).ShouldBeEmpty();
        }
    }
}
