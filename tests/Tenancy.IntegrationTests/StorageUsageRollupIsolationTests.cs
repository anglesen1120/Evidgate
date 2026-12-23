using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.StorageUsageExpect;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The storage roll-up's boundary behaviour for an unmeasured quantity, a tenant's own rows, and an already-issued
/// billing month: a null egress with its reason and no egress ledger row, an all-pending project as a zero row,
/// org A never reading or writing org B, and the ledger's own re-date rule applied to a late March day.
/// </summary>
[Trait("Category", "Docker")]
public sealed class StorageUsageRollupIsolationTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task StorageUsageRollup_NoEgressData_NoEgressLedger_AllPendingUploadYieldsZeroRow()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("egress", projects: 3);
        var (org, measured, pending, empty) = (seeded.Org, seeded.Projects[0], seeded.Projects[1], seeded.Projects[2]);

        await world.SeedArtifactAsync(org, measured, seeded.RunId, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));
        await world.SeedArtifactAsync(org, pending, seeded.RunId, "pending_upload", 123, Utc(2, 26), Utc(2, 26));

        await world.InvokeProjectAsync(org, measured);
        await world.InvokeProjectAsync(org, pending);
        await world.InvokeProjectAsync(org, empty);

        (await world.DailyRowsAsync(org, empty)).ShouldBe(new[]
        {
            ZeroDay(2, 24), ZeroDay(2, 25), ZeroDay(2, 26), ZeroDay(2, 27),
            ZeroDay(2, 28), ZeroDay(3, 1), ZeroDay(3, 2),
        });
        (await world.LedgerRowsAsync(org, empty)).ShouldBeEmpty();
        (await world.DailyRowsAsync(org, measured)).ShouldBe(OneGigabyteDailyWindow());
        var pendingRows = await world.DailyRowsAsync(org, pending);
        pendingRows.ShouldBe(new[]
        {
            ZeroDay(2, 24), ZeroDay(2, 25), ZeroDay(2, 26), ZeroDay(2, 27),
            ZeroDay(2, 28), ZeroDay(3, 1), ZeroDay(3, 2),
        });
        pendingRows.ShouldAllBe(row =>
            row.EgressBytes == null && row.EgressReason == "unavailable" && row.BytesStored == 0 && row.Objects == 0);
        (await world.LedgerRowsAsync(org, pending)).ShouldBeEmpty();
        (await world.LedgerRowsAsync(org, measured)).ShouldBe(OneGigabyteLedger(org, measured));
        (await world.RowCountAsync(
            "select count(*) from public.usage_ledger_entry where metric <> 'artifact_gb_month' or billing_key ilike '%egress%'"))
            .ShouldBe(0);
        (await world.RowCountAsync(
            "select count(*) from public.storage_usage_daily where egress_bytes is not null or egress_unavailable_reason <> 'unavailable'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task StorageUsageRollup_OrgAScope_ReadsAndWritesOnlyOrgARows()
    {
        var token = TestContext.Current.CancellationToken;
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var orgA = await world.SeedOrgAsync("tenant-a", projects: 1);
        var orgB = await world.SeedOrgAsync("tenant-b", projects: 1);
        var (projectA, projectB) = (orgA.Projects[0], orgB.Projects[0]);
        foreach (var (org, project, run) in new[]
        {
            (orgA.Org, projectA, orgA.RunId),
            (orgB.Org, projectB, orgB.RunId),
        })
        {
            await world.SeedArtifactAsync(org, project, run, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));
            await world.InvokeProjectAsync(org, project);
        }

        await using var services = world.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        var factory = provider.GetRequiredService<ITenantScopeFactory>();
        var db = provider.GetRequiredService<ITenantDb>();

        await using (var scopeA = await factory.BeginAsync(orgA.Org, null, false, token))
        {
            (await db.ScalarAsync<long>("select count(*) from public.storage_usage_daily", cancellationToken: token))
                .ShouldBe(7);
            (await db.ScalarAsync<long>(
                $"select count(*) from public.storage_usage_daily where org_id = '{orgB.Org:D}'", cancellationToken: token))
                .ShouldBe(0);
            (await db.ScalarAsync<long>(
                $"select count(*) from public.usage_ledger_entry where org_id = '{orgB.Org:D}'", cancellationToken: token))
                .ShouldBe(0);
            (await db.ScalarAsync<long>("select count(*) from public.usage_ledger_entry", cancellationToken: token))
                .ShouldBe(4);

            var inserted = await db.ExecuteAsync(
                """
                insert into public.storage_usage_daily
                    (id, org_id, project_id, day, bytes_stored, objects, byte_seconds, gb_month, artifact_failures)
                values (@Id, @OrgId, @ProjectId, date '2026-03-10', 0, 0, 0, 0, 0)
                """,
                new { Id = Guid.CreateVersion7(), OrgId = orgA.Org, ProjectId = projectA },
                token);
            inserted.ShouldBe(1);
            await scopeA.CommitAsync(token);
        }

        await using (var scopeA = await factory.BeginAsync(orgA.Org, null, false, token))
        {
            var refused = await Should.ThrowAsync<PostgresException>(() => db.ExecuteAsync(
                """
                insert into public.storage_usage_daily
                    (id, org_id, project_id, day, bytes_stored, objects, byte_seconds, gb_month, artifact_failures)
                values (@Id, @OrgId, @ProjectId, date '2026-03-11', 0, 0, 0, 0, 0)
                """,
                new { Id = Guid.CreateVersion7(), OrgId = orgB.Org, ProjectId = projectB },
                token));
            refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }

        await using (var scopeB = await factory.BeginAsync(orgB.Org, null, true, token))
        {
            (await db.ScalarAsync<long>("select count(*) from public.storage_usage_daily", cancellationToken: token))
                .ShouldBe(7);
            (await db.ScalarAsync<long>(
                $"select count(*) from public.storage_usage_daily where org_id = '{orgA.Org:D}'", cancellationToken: token))
                .ShouldBe(0);
            (await db.ScalarAsync<long>("select count(*) from public.usage_ledger_entry", cancellationToken: token))
                .ShouldBe(4);
        }

        (await world.RowCountAsync(
            "select count(*) from public.storage_usage_daily where day in (date '2026-03-10', date '2026-03-11')"))
            .ShouldBe(1, "only org A's own insert committed; the cross-org insert was refused");
    }

    [Fact]
    public async Task StorageUsageRollup_IssuedMonth_LedgerRedatesAndAudits()
    {
        await using var world = await StorageUsageWorld.StartAsync(fixture);
        var seeded = await world.SeedOrgAsync("issued");
        var (org, project) = (seeded.Org, seeded.Projects[0]);
        await world.SeedArtifactAsync(org, project, seeded.RunId, "ready", 1_000_000_000, Utc(2, 27), Utc(2, 27));
        await world.IssueStatementAsync(org, "2026-03");

        await world.InvokeProjectAsync(org, project);

        (await world.DailyRowsAsync(org, project)).ShouldBe(OneGigabyteDailyWindow());
        (await world.LedgerRowsAsync(org, project)).ShouldBe(new[]
        {
            Ledger(org, project, 2, 27, 0.035714285714m, "2026-02"),
            Ledger(org, project, 2, 28, 0.035714285715m, "2026-02"),
            Redated(org, project, 1, 0.032258064516m),
            Redated(org, project, 2, 0.032258064516m),
        });
        // Each day is its own transaction, so each re-dated entry gets its own audit row.
        (await world.RedateAuditAsync(org)).ShouldBe(["2026-03|2026-04|1", "2026-03|2026-04|1"]);
    }

    private static LedgerRow Redated(Guid org, Guid project, int day, decimal quantity) =>
        Ledger(org, project, 3, day, quantity, "2026-04") with { OriginalPeriod = "2026-03" };
}
