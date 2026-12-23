using Evidgate.Modules.Evidence.Application.Deletion;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Retention over one tenant that holds both sorts of artifact: run-bound evidence and run-less requirement inputs.
/// Input artifacts are due by age alone; run-bound artifacts keep their settled-run rule; an artifact a stored
/// generation names through its intake is never due; and a missing run is never treated as settled.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionInputTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task MixedTenant_ExpiresExpiredInputAndSettledRunBoundOnly()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var runningRun = await world.SeedRunAsync(tenant, "running");
        var dueRunBound = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var dueInput = await world.SeedArtifactAsync(
            tenant, InputSeed("requirement_document", "application/pdf", Now.AddDays(-15)), Now);
        var explicitPastInput = await world.SeedArtifactAsync(
            tenant,
            InputSeed("requirement_image", "image/png", Now, expiresAt: Now.AddSeconds(-1)),
            Now);
        var freshRunBound = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-2) }, Now);
        var freshInput = await world.SeedArtifactAsync(
            tenant, InputSeed("requirement_document", "application/pdf", Now.AddDays(-2)), Now);
        var runningRunBound = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { RunId = runningRun, CreatedAt = Now.AddDays(-15) }, Now);
        var explicitFutureInput = await world.SeedArtifactAsync(
            tenant,
            InputSeed("requirement_image", "image/png", Now.AddDays(-60), expiresAt: Now.AddDays(1)),
            Now);

        await world.RunRetentionAsync(tenant, Now);

        foreach (var due in new[] { dueRunBound, dueInput, explicitPastInput })
        {
            (await world.StateAsync(tenant, due.Id)).ShouldBe("deleted");
            (await world.ObjectExistsAsync(due.ObjectKey)).ShouldBeFalse();
            (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, due.Id)).ShouldBe(1);
        }

        foreach (var kept in new[] { freshRunBound, freshInput, runningRunBound, explicitFutureInput })
        {
            (await world.StateAsync(tenant, kept.Id)).ShouldBe("ready");
            (await world.ObjectExistsAsync(kept.ObjectKey)).ShouldBeTrue();
            (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, kept.Id)).ShouldBe(0);
        }

        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(3);
    }

    /// <summary>
    /// A run row that does not exist (a broken reference left by an older schema) is not a settled run: the due
    /// read must not substitute a terminal state for the missing row and expire the artifact.
    /// </summary>
    [Fact]
    public async Task MissingRun_IsNeverTreatedAsTerminal()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var missingRunArtifact = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                RunId = Guid.CreateVersion7(),
                AttemptId = Guid.CreateVersion7(),
                SkipForeignKeys = true,
                CreatedAt = Now.AddDays(-60),
            },
            Now);
        var dueInput = await world.SeedArtifactAsync(
            tenant, InputSeed("requirement_document", "application/pdf", Now.AddDays(-60)), Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, missingRunArtifact.Id)).ShouldBe(
            "ready", "a missing run must not be coalesced into a settled state");
        (await world.ObjectExistsAsync(missingRunArtifact.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, missingRunArtifact.Id)).ShouldBe(0);
        (await world.StateAsync(tenant, dueInput.Id)).ShouldBe("deleted");
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, dueInput.Id)).ShouldBe(1);
    }

    /// <summary>
    /// An artifact referenced by an intake a stored generation names is never due, whatever its sort; the other
    /// expired input in the same run is still deleted, so the sweep is shown to have run.
    /// </summary>
    [Fact]
    public async Task UsedIntakeArtifacts_AreNeverDue_ForInputAndLegacyRunBound()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var usedInput = await world.SeedArtifactAsync(
            tenant, InputSeed("requirement_image", "image/png", Now.AddDays(-60)), Now);
        var usedInputIntake = await world.SeedUsedIntakeAsync(tenant, usedInput.Id);
        var legacyRunBound = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                Kind = "requirement_image",
                MediaType = "image/png",
                RunId = tenant.RunId,
                AttemptId = Guid.CreateVersion7(),
                SkipForeignKeys = true,
                CreatedAt = Now.AddDays(-60),
            },
            Now);
        var legacyIntake = await world.SeedUsedIntakeAsync(tenant, legacyRunBound.Id);
        var dueInput = await world.SeedArtifactAsync(
            tenant, InputSeed("requirement_document", "application/pdf", Now.AddDays(-60)), Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, dueInput.Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(dueInput.ObjectKey)).ShouldBeFalse();
        (await world.StateAsync(tenant, usedInput.Id)).ShouldBe(
            "ready", "a stored generation names this input's intake, so the input is never due");
        (await world.ObjectExistsAsync(usedInput.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, usedInput.Id)).ShouldBe(0);
        (await world.StateAsync(tenant, legacyRunBound.Id)).ShouldBe(
            "ready", "the used-intake exclusion holds for a run-bound artifact too");
        (await world.ObjectExistsAsync(legacyRunBound.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, legacyRunBound.Id)).ShouldBe(0);
        (await world.CatalogLinesAsync(
            $"select count(*)::text from public.authoring_intake where org_id = '{tenant.Org:D}' "
            + $"and id in ('{usedInputIntake:D}', '{legacyIntake:D}')"))
            .ShouldBe(["2"], "nothing of a used intake is deleted");
    }

    private static ArtifactSeed InputSeed(string kind, string mediaType, DateTimeOffset createdAt, DateTimeOffset? expiresAt = null) =>
        new()
        {
            Input = true,
            Kind = kind,
            MediaType = mediaType,
            CreatedAt = createdAt,
            ExpiresAt = expiresAt,
        };
}
