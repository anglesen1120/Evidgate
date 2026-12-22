using Evidgate.Modules.Evidence.Application.Deletion;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Check (6): one organization's retention run touches only that organization's rows, objects and audit chain, and its
/// policy window never decides another tenant's artifacts.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionIsolationTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<PostgresTenancyFixture>, IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task OneOrgRun_DeletesOnlyThatOrgsExpiredArtifact()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var first = await world.SeedTenantAsync("van");
        var second = await world.SeedTenantAsync("hai");
        var firstArtifact = await world.SeedArtifactAsync(
            first, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var secondArtifact = await world.SeedArtifactAsync(
            second, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);

        await world.RunRetentionAsync(first, Now);

        (await world.StateAsync(first, firstArtifact.Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(firstArtifact.ObjectKey)).ShouldBeFalse();
        (await world.StateAsync(second, secondArtifact.Id)).ShouldBe("ready");
        (await world.ObjectExistsAsync(secondArtifact.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(second, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(0);

        await world.RunRetentionAsync(second, Now);

        (await world.StateAsync(second, secondArtifact.Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(secondArtifact.ObjectKey)).ShouldBeFalse();
    }

    [Fact]
    public async Task OneOrgsPolicy_DoesNotExpireAnotherOrgsArtifact()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var strict = await world.SeedTenantAsync("strict");
        var lenient = await world.SeedTenantAsync("lenient");
        await world.SetPolicyAsync(strict, artifactDays: 3, metadataDays: 30);
        await world.SetPolicyAsync(lenient, artifactDays: 60, metadataDays: 90);
        var strictArtifact = await world.SeedArtifactAsync(
            strict, new ArtifactSeed { CreatedAt = Now.AddDays(-20) }, Now);
        var lenientArtifact = await world.SeedArtifactAsync(
            lenient, new ArtifactSeed { CreatedAt = Now.AddDays(-20) }, Now);

        await world.RunRetentionAsync(strict, Now);

        (await world.StateAsync(strict, strictArtifact.Id)).ShouldBe("deleted");
        (await world.StateAsync(lenient, lenientArtifact.Id)).ShouldBe(
            "ready", "the strict tenant's window is not read by the other tenant's due predicate");

        await world.RunRetentionAsync(lenient, Now);

        (await world.StateAsync(lenient, lenientArtifact.Id)).ShouldBe(
            "ready", "its own sixty-day window still keeps a twenty-day-old artifact");
    }
}
