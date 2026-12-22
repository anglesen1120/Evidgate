using Evidgate.Modules.Evidence.Application.Deletion;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What the retention job deletes, what it must leave, and which policy window decides. Every case runs the
/// production handler over a dedicated real database and the class's real bucket, so the object state and the audit
/// row are observed where the job wrote them.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionDeleteTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Fact]
    public async Task ExpiredReadyArtifact_IsDeleted_WithOneAuditRow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.RowExistsAsync(tenant, seeded.Id)).ShouldBeTrue("the row is soft-deleted, never removed");
        (await world.FailureCodeAsync(tenant, seeded.Id)).ShouldBeNull();
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeFalse("the object is gone from the bucket");
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(1);
        (await world.AuditRowsAsync(tenant, ArtifactSweeps.ObjectDeletedAction))
            .ShouldBe([$"system|system|artifact|{seeded.Id:D}"]);
        (await world.CatalogLinesAsync(
            $"select count(*)::text from public.audit_log where org_id = '{tenant.Org:D}'"))
            .ShouldBe(["1"], "the run writes one tenant audit row for the one expired artifact");
    }

    [Fact]
    public async Task DefaultWindow_EndsExactlyAtFourteenDays_AndExplicitExpiresAtWins()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var due = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-14) }, Now);
        var oneSecondShort = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-14).AddSeconds(1) }, Now);
        var explicitPast = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { CreatedAt = Now, ExpiresAt = Now.AddSeconds(-1) },
            Now);
        var explicitFuture = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { CreatedAt = Now.AddDays(-30), ExpiresAt = Now.AddDays(1) },
            Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, due.Id)).ShouldBe("deleted");
        (await world.StateAsync(tenant, oneSecondShort.Id)).ShouldBe(
            "ready", "one second before fourteen days is not yet due");
        (await world.ObjectExistsAsync(oneSecondShort.ObjectKey)).ShouldBeTrue();
        (await world.StateAsync(tenant, explicitPast.Id)).ShouldBe("deleted");
        (await world.StateAsync(tenant, explicitFuture.Id)).ShouldBe(
            "ready", "an expires_at in the future overrides the created_at window");
        (await world.ObjectExistsAsync(explicitFuture.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, oneSecondShort.Id)).ShouldBe(0);
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, explicitFuture.Id)).ShouldBe(0);
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("incomplete")]
    [InlineData("canceled")]
    public async Task TerminalRun_LeavesTheArtifactDue(string runState)
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var runId = await world.SeedRunAsync(tenant, runState);
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { RunId = runId, CreatedAt = Now.AddDays(-15) }, Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
    }

    [Theory]
    [InlineData("created")]
    [InlineData("queued")]
    [InlineData("running")]
    [InlineData("collecting")]
    public async Task NonTerminalRun_KeepsTheArtifactReady(string runState)
    {
        // A due-query that loses the terminal-run condition deletes this row and turns this test red.
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var runId = await world.SeedRunAsync(tenant, runState);
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { RunId = runId, CreatedAt = Now.AddDays(-15) }, Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("ready", $"a {runState} run is not settled");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(0);
    }

    [Fact]
    public async Task OpenParseTask_OpenScanTask_AndUndispatchedOutbox_KeepTheArtifact_FinishedTaskDoesNot()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var openParse = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var openScan = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var undispatched = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var finished = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        await world.SeedTaskAsync(tenant, openParse.Id, "artifact_parse", "queued");
        await world.SeedTaskAsync(tenant, openScan.Id, "artifact_secret_scan", "active");
        await world.SeedOutboxAsync(tenant, undispatched.Id, "artifact_parse");
        await world.SeedTaskAsync(tenant, finished.Id, "artifact_parse", "done");

        await world.RunRetentionAsync(tenant, Now);

        foreach (var kept in new[] { openParse, openScan, undispatched })
        {
            (await world.StateAsync(tenant, kept.Id)).ShouldBe("ready");
            (await world.ObjectExistsAsync(kept.ObjectKey)).ShouldBeTrue();
            (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, kept.Id)).ShouldBe(0);
        }

        (await world.StateAsync(tenant, finished.Id)).ShouldBe(
            "deleted", "a done task is not open work: the artifact is due");
    }

    [Fact]
    public async Task ProjectPolicy_OverridesTheDefaultWindow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        await world.SetPolicyAsync(tenant, artifactDays: 3, metadataDays: 30);
        var past = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-4) }, Now);
        var inside = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-2) }, Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, past.Id)).ShouldBe("deleted");
        (await world.StateAsync(tenant, inside.Id)).ShouldBe("ready");
    }

    [Fact]
    public async Task ShortenedPolicy_AppliesOnTheNextRun()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-10) }, Now);

        await world.RunRetentionAsync(tenant, Now);
        (await world.StateAsync(tenant, seeded.Id)).ShouldBe(
            "ready", "ten days is inside the default fourteen-day window");

        await world.SetPolicyAsync(tenant, artifactDays: 4, metadataDays: 30);
        await world.RunRetentionAsync(tenant, Now.AddDays(1));

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe(
            "deleted", "the changed project policy counts on the next run, not only for new rows");
    }

    [Fact]
    public async Task SecretRejectedPendingDelete_FinishesKeepingItsFailureCode()
    {
        // A row the scan already moved to pending_delete is finished too, and its code is not rewritten.
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed
            {
                State = "pending_delete",
                FailureCode = "secret_rejected",
                ScanState = "flagged",
                Sensitivity = "sensitive",
                CreatedAt = Now,
            },
            Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.FailureCodeAsync(tenant, seeded.Id)).ShouldBe("secret_rejected");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeFalse();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task ReprocessRequestWithNoReport_HoldsItsArtifactForSevenDaysOnly()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var source = await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-1) }, Now);
        var report = await world.SeedRawReportAsync(tenant, source.Id);
        var waiting = await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var abandoned = await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        await world.SeedReprocessAsync(tenant, waiting.Id, report, Now.AddDays(-6));
        await world.SeedReprocessAsync(tenant, abandoned.Id, report, Now.AddDays(-8));

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, waiting.Id)).ShouldBe("ready", "the request may still be worked");
        (await world.StateAsync(tenant, abandoned.Id)).ShouldBe("deleted", "a dead request holds nothing for ever");
    }

    [Fact]
    public async Task RetentionRun_ChangesNoRunRevisionOrDecisionRow()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var before = await world.EvidenceSnapshotAsync(tenant);
        before.ShouldNotBeEmpty("the run and its history are the rows under assertion");

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.EvidenceSnapshotAsync(tenant)).ShouldBe(
            before, "retention removes evidence, it never revises a run, revision, completeness or decision row");
    }
}
