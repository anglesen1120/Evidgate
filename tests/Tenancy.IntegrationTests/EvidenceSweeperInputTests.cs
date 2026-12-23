using Evidgate.Modules.Evidence.Domain;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The orphan sweeper over a run-less input artifact: an input object a live row accounts for is kept, and an
/// input key no row names is reaped once past the grace period.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceSweeperInputTests(
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task Sweep_InputKey_KeepsAccountedObject_AndDeletesUnreferencedInputKey()
    {
        await using var world = await EvidenceSweeperWorld.StartAsync(fixture, store, hosts);
        var accounted = await world.SeedInputAsync();
        var old = world.Clock.GetUtcNow() - TimeSpan.FromHours(100);
        world.Age(accounted.ObjectKey, old);

        var unreferencedId = Guid.CreateVersion7();
        var unreferencedKey = ArtifactKeyMinter.Input(world.Org, world.Project, unreferencedId);
        await world.PutAsync(unreferencedKey, "orphan-input"u8.ToArray());
        world.Age(unreferencedKey, old);

        await world.RunAsync();

        (await world.ObjectExistsAsync(accounted.ObjectKey)).ShouldBeTrue(
            "a ready input row still accounts for its object");
        (await world.ObjectExistsAsync(unreferencedKey)).ShouldBeFalse(
            "an input key no row names is an orphan once past the grace period");
        (await world.AuditsAsync()).ShouldBe(
            [$"artifact.swept_orphan|artifact|{unreferencedId:D}|system/system|"]);
    }
}
