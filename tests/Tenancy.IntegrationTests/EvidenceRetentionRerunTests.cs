using Evidgate.Modules.Evidence.Application.Deletion;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The retention job after a half-failure: the rows whose objects were already removed are not attempted again, the
/// runner's next pass clears the rest and writes each missing audit row once, and a further pass changes nothing.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionRerunTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task Retention_Rerun_ConvergesAfterHalfFailure()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = new List<SeededArtifact>();
        for (var index = 0; index < 3; index++)
        {
            seeded.Add(await world.SeedArtifactAsync(
                tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now));
        }

        var ordered = seeded.OrderBy(item => item.Id.ToString("D"), StringComparer.Ordinal).ToList();
        var storage = new RetentionFaultStorage(world.Storage)
        {
            RefusesDelete = key => key != ordered[0].ObjectKey,
        };

        await world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage });

        (await world.StateAsync(tenant, ordered[0].Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(ordered[0].ObjectKey)).ShouldBeFalse();
        foreach (var pending in ordered.Skip(1))
        {
            (await world.StateAsync(tenant, pending.Id)).ShouldBe("pending_delete");
            (await world.ObjectExistsAsync(pending.ObjectKey)).ShouldBeTrue();
        }

        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(1);

        await world.RunRetentionAsync(tenant, Now);

        foreach (var artifact in ordered)
        {
            (await world.StateAsync(tenant, artifact.Id)).ShouldBe("deleted");
            (await world.ObjectExistsAsync(artifact.ObjectKey)).ShouldBeFalse();
        }

        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(3);

        var rows = await world.CatalogLinesAsync(
            $"select row_to_json(a)::text from public.artifact a where a.org_id = '{tenant.Org:D}' order by a.id");
        var audits = await world.CatalogLinesAsync(
            $"select row_to_json(l)::text from public.audit_log l where l.org_id = '{tenant.Org:D}' order by l.seq");
        var objects = await ObjectStatesAsync(world, ordered);

        await world.RunRetentionAsync(tenant, Now);

        (await world.CatalogLinesAsync(
            $"select row_to_json(a)::text from public.artifact a where a.org_id = '{tenant.Org:D}' order by a.id"))
            .ShouldBe(rows, "the third run changes no artifact row");
        (await world.CatalogLinesAsync(
            $"select row_to_json(l)::text from public.audit_log l where l.org_id = '{tenant.Org:D}' order by l.seq"))
            .ShouldBe(audits, "the third run writes no additional tenant audit row");
        (await ObjectStatesAsync(world, ordered)).ShouldBe(objects, "the third run changes no object");
    }

    private static async Task<IReadOnlyList<string>> ObjectStatesAsync(
        EvidenceRetentionWorld world,
        IEnumerable<SeededArtifact> artifacts)
    {
        var states = new List<string>();
        foreach (var artifact in artifacts)
        {
            states.Add($"{artifact.Id:D}={await world.ObjectExistsAsync(artifact.ObjectKey)}");
        }

        return states;
    }
}
