using System.Text.Json;
using Evidgate.Modules.Evidence.Application.Deletion;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A failure at any step after a row is marked leaves it <c>pending_delete</c>, a retry converges, and the
/// object is never written off while a HEAD still finds it. The cases inject their failure through the storage seam or
/// a temporary trigger on <c>audit_log</c>, then let a healthy run finish the same row.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceRetentionFailureTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    : IClassFixture<SeaweedFsStore>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly SeaweedFsStore _store = store;

    [Theory]
    [InlineData(RetentionFault.CrashBeforeDelete)]
    [InlineData(RetentionFault.DeleteThenFail)]
    [InlineData(RetentionFault.RefuseDelete)]
    [InlineData(RetentionFault.FailHeadAfterDelete)]
    public async Task InjectedFailureAfterMark_LeavesPendingDelete_AndRetryConverges(RetentionFault fault)
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var storage = new RetentionFaultStorage(world.Storage) { Fault = fault };

        await Record.ExceptionAsync(() =>
            world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage }));

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("pending_delete");
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id))
            .ShouldBe(0, "no audit row exists until the deletion commits");
        (await world.RowExistsAsync(tenant, seeded.Id)).ShouldBeTrue();

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeFalse();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(1);

        await world.RunRetentionAsync(tenant, Now);
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id))
            .ShouldBe(1, "a converged row is not audited twice");
    }

    [Fact]
    public async Task ObjectsThatAlwaysRefuseDeletion_DoNotBlockTheOnesBehindThem()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = new List<SeededArtifact>();
        for (var index = 0; index <= ArtifactSweeps.ConsecutiveFailureLimit; index++)
        {
            seeded.Add(await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now));
        }

        // The pending read goes by id: every object ahead of the last one refuses.
        var ordered = seeded.OrderBy(item => item.Id.ToString("D"), StringComparer.Ordinal).ToList();
        var healthy = ordered[^1];
        var storage = new RetentionFaultStorage(world.Storage) { RefusesDelete = key => key != healthy.ObjectKey };

        await world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage });

        (await world.StateAsync(tenant, healthy.Id)).ShouldBe("deleted");
        (await world.StateAsync(tenant, ordered[0].Id)).ShouldBe("pending_delete");
    }

    [Fact]
    public async Task RefusedDeletionsFromASilentStore_StopThePass()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        for (var index = 0; index <= ArtifactSweeps.ConsecutiveFailureLimit; index++)
        {
            await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        }

        var storage = new RetentionFaultStorage(world.Storage)
        {
            RefusesDelete = _ => true,
            Fault = RetentionFault.FailHeadAfterDelete,
        };

        await Should.ThrowAsync<InvalidOperationException>(
            () => world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage }));

        storage.Deletes.ShouldBe(ArtifactSweeps.ConsecutiveFailureLimit);
    }

    [Fact]
    public async Task NoOpDelete_HeadStillFindsObject_TaskFails_RowStaysPending_AndRetryConverges()
    {
        // This test goes red if `deleted` is written without the HEAD check: the object is still there.
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var storage = new RetentionFaultStorage(world.Storage) { Fault = RetentionFault.IgnoreDelete };

        await Should.ThrowAsync<InvalidOperationException>(
            () => world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage }));

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe(
            "pending_delete", "the object store still reports the object, so the row is not deleted");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeTrue();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(0);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeFalse();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(1);
    }

    [Fact]
    public async Task CanaryFails_WhenBucketHoldsNoneOfTheTenantsReadyEvidence_ChangesNothing()
    {
        // Removing the store check makes this test red: the due row would be marked and its absent object "deleted".
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var expired = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15), StoreObject = false }, Now);
        var pending = await world.SeedArtifactAsync(
            tenant,
            new ArtifactSeed { State = "pending_delete", CreatedAt = Now, StoreObject = false },
            Now);
        var storage = new RetentionFaultStorage(world.Storage);

        await world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = storage });

        storage.Heads.ShouldBe(1, "the canary's newest set probed the tenant's only ready key and failed before the oldest set");
        storage.Deletes.ShouldBe(0, "a failed canary deletes nothing");
        (await world.StateAsync(tenant, expired.Id)).ShouldBe("ready", "the due row is not even marked");
        (await world.StateAsync(tenant, pending.Id)).ShouldBe("pending_delete");
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction)).ShouldBe(0);

        await world.RunRetentionAsync(tenant, Now);
        (await world.StateAsync(tenant, expired.Id)).ShouldBe("ready", "still absent: no healthy run may delete it");
    }

    [Fact]
    public async Task AuditInsertFailureBeforeLastCommit_RollsBackToPendingDelete_AndRetryConverges()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        await InstallAuditFailureAsync(world.Database);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);

        await Should.ThrowAsync<Exception>(() => world.RunRetentionAsync(tenant, Now));

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe(
            "pending_delete", "the row update and its audit row share one transaction, so both rolled back");
        (await world.ObjectExistsAsync(seeded.ObjectKey)).ShouldBeFalse();
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(0);

        await DropAuditFailureAsync(world.Database);
        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("deleted");
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id)).ShouldBe(1);

        await world.RunRetentionAsync(tenant, Now);
        (await world.AuditCountAsync(tenant, ArtifactSweeps.ObjectDeletedAction, seeded.Id))
            .ShouldBe(1, "a retried commit never writes a second audit row");
    }

    [Fact]
    public async Task RunningRunArtifact_Survives_WhileTerminalArtifactIsDeleted()
    {
        // Removing the terminal-run condition from the due query makes this test red: the running row would be due.
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var runningRun = await world.SeedRunAsync(tenant, "running");
        var running = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { RunId = runningRun, CreatedAt = Now.AddDays(-15) }, Now);
        var settled = await world.SeedArtifactAsync(
            tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);

        await world.RunRetentionAsync(tenant, Now);

        (await world.StateAsync(tenant, running.Id)).ShouldBe("ready");
        (await world.ObjectExistsAsync(running.ObjectKey)).ShouldBeTrue();
        (await world.StateAsync(tenant, settled.Id)).ShouldBe("deleted");
    }

    [Fact]
    public async Task PartCutWithNothingConfirmed_ContinuesToTheRowsBehind_AndTheFinishedRunFails()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = new List<SeededArtifact>();
        for (var index = 0; index < 2; index++)
        {
            seeded.Add(await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now));
        }

        var ordered = seeded.OrderBy(item => item.Id.ToString("D"), StringComparer.Ordinal).ToList();
        var clock = new FakeTimeProvider(Now);
        var cut = new RetentionFaultStorage(world.Storage)
        {
            // The first delete uses up the whole time budget and is refused.
            RefusesDelete = _ =>
            {
                clock.Advance(ArtifactSweeps.TimeBudget);
                return true;
            },
        };

        await world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = cut, Clock = clock });

        var payload = (await world.CatalogLinesAsync(
            $"select payload::text from public.task where org_id = '{tenant.Org:D}' and task_type = '{ArtifactSweeps.RetentionTaskType}'"))
            .ShouldHaveSingleItem();
        using var continuation = JsonDocument.Parse(payload);
        continuation.RootElement.GetProperty("after").GetGuid().ShouldBe(ordered[0].Id);
        continuation.RootElement.GetProperty("tried").GetBoolean().ShouldBeTrue();
        continuation.RootElement.GetProperty("confirmed").GetBoolean().ShouldBeFalse();

        await world.RunRetentionAsync(
            tenant, Now, new RetentionRun { Part = 1, After = ordered[0].Id, Tried = true });
        (await world.StateAsync(tenant, ordered[1].Id)).ShouldBe("deleted");

        // A last part with nothing left still fails the run when no part ever confirmed a deletion.
        await Should.ThrowAsync<InvalidOperationException>(() => world.RunRetentionAsync(
            tenant, Now, new RetentionRun { Part = 1, After = ordered[1].Id, Tried = true }));
    }

    [Fact]
    public async Task LastRowSpendsTheBudget_NextPartOnlyPurges_AndTheRunFails()
    {
        await using var world = await EvidenceRetentionWorld.StartAsync(_fixture, _store);
        var tenant = await world.SeedTenantAsync();
        var seeded = await world.SeedArtifactAsync(tenant, new ArtifactSeed { CreatedAt = Now.AddDays(-15) }, Now);
        var clock = new FakeTimeProvider(Now);
        var cut = new RetentionFaultStorage(world.Storage)
        {
            RefusesDelete = _ =>
            {
                clock.Advance(ArtifactSweeps.TimeBudget);
                return true;
            },
        };

        await world.RunRetentionAsync(tenant, Now, new RetentionRun { Storage = cut, Clock = clock });

        var payload = (await world.CatalogLinesAsync(
            $"select payload::text from public.task where org_id = '{tenant.Org:D}' and task_type = '{ArtifactSweeps.RetentionTaskType}'"))
            .ShouldHaveSingleItem();
        using var continuation = JsonDocument.Parse(payload);
        continuation.RootElement.GetProperty("passEnded").GetBoolean().ShouldBeTrue();

        // The store would delete now, so only skipping the ended pass leaves the row pending and fails the run.
        await Should.ThrowAsync<InvalidOperationException>(() => world.RunRetentionAsync(
            tenant, Now, new RetentionRun { Part = 1, Tried = true, PassEnded = true }));
        (await world.StateAsync(tenant, seeded.Id)).ShouldBe("pending_delete");
    }

    private Task InstallAuditFailureAsync(string database) =>
        _fixture.ExecuteAsync(
            database,
            """
            create or replace function public.retention_test_fail_audit() returns trigger
              language plpgsql
              as $$
              begin
                if new.action = 'artifact.object_deleted' then
                  raise exception 'audit_log refused the row' using errcode = '23514';
                end if;
                return new;
              end
              $$;
            drop trigger if exists retention_test_fail_audit on public.audit_log;
            create trigger retention_test_fail_audit
              before insert on public.audit_log
              for each row execute function public.retention_test_fail_audit();
            """);

    private Task DropAuditFailureAsync(string database) =>
        _fixture.ExecuteAsync(
            database,
            "drop trigger if exists retention_test_fail_audit on public.audit_log; "
            + "drop function if exists public.retention_test_fail_audit();");
}
