using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// Every refusal the context settle guard raises, run as the app role and as the owner, with a positive control for
// each legal shape. The app role holds column grants only, so every row writes only granted columns.
public sealed partial class IncidentRecordingTests
{
    private sealed record GuardWorld(
        DedicatedDatabase Owned,
        World World,
        Guid[] Incidents,
        Guid ExtraAttempt,
        Guid Trace0,
        Guid Dom0,
        Guid A11y0,
        Guid Dom1Valid,
        Guid Dom1NotReady,
        Guid Dom1Other,
        Guid TraceKind,
        Guid Dom1Unbound);

    private sealed record GuardRefusal(string Label, string Sql, string Constraint);

    [Fact]
    public async Task Guard_RefusalTable_RefusesEverySettleRule_ForAppAndOwner()
    {
        var guard = await SeedGuardWorldAsync();
        await using var owned = guard.Owned;
        await using var world = guard.World;

        (await VisibleArtifactsAsync(world, guard.Dom0)).ShouldBe(1, "the owner must see the artifact a positive link reads");
        var rows = GuardRefusals(guard);
        rows.Count.ShouldBeGreaterThanOrEqualTo(15);
        foreach (var row in rows)
        {
            await AssertRefusedAsync(guard, app: true, row);
            await AssertRefusedAsync(guard, app: false, row);
        }

        var positives = GuardPositives(guard);
        positives.Count.ShouldBeGreaterThanOrEqualTo(4);
        foreach (var sql in positives)
        {
            (await RunGuardRowAsync(guard, app: true, sql)).ShouldBe(1, "legal settle as the app role");
            (await RunGuardRowAsync(guard, app: false, sql)).ShouldBe(1, "legal settle as the owner");
        }
    }

    private async Task AssertRefusedAsync(GuardWorld guard, bool app, GuardRefusal row)
    {
        var connection = app
            ? fixture.AppConnectionString(guard.World.Database)
            : fixture.OwnerConnectionString(guard.World.Database);
        await using var scope = await TenantScope.BeginAsync(connection, app ? guard.World.Org : null);

        var error = await scope.CaptureErrorAsync(row.Sql);

        error.SqlState.ShouldBe("23514", row.Label);
        error.ConstraintName.ShouldBe(row.Constraint, row.Label);
    }

    private async Task<long> VisibleArtifactsAsync(World world, Guid artifactId)
    {
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database));
        return await owner.ScalarAsync<long>($"select count(*) from public.artifact where id = '{artifactId:D}'");
    }

    private async Task<int> RunGuardRowAsync(GuardWorld guard, bool app, string sql)
    {
        var connection = app
            ? fixture.AppConnectionString(guard.World.Database)
            : fixture.OwnerConnectionString(guard.World.Database);
        await using var scope = await TenantScope.BeginAsync(connection, app ? guard.World.Org : null);
        return await scope.ExecuteAsync(sql);
    }

    private static List<GuardRefusal> GuardRefusals(GuardWorld g)
    {
        var e = g.Incidents;
        string Id(Guid id) => id.ToString("D");
        string Settle(string sets) => $"context_state = 'partial', context_settled_at = now(), {sets}";
        return
        [
            new("insert with context", InsertGuardIncidentSql(g.World, g.ExtraAttempt, "error_class", "'timeout'"), "incident_context_insert"),
            new("state without settle time", Update(e[0], "context_state = 'partial'"), "incident_context_settle_time"),
            new("uncaptured settle with context", Update(e[3], "context_state = 'partial', context_settled_at = now(), error_text = 'x'"), "incident_context_settle_uncaptured"),
            new("settle twice", Update(e[4], "context_settled_at = now() + interval '1 second'"), "incident_context_settled_once"),
            new("captured column changed", Update(e[1], "error_text = 'changed'"), "incident_context_immutable"),
            new("linked file cleared", Update(e[1], Settle("trace_artifact_id = null")), "incident_context_file_kept"),
            new("file not ready", Update(e[1], Settle($"dom_artifact_id = '{Id(g.Dom1NotReady)}'")), "incident_context_file_ready"),
            new("file of another attempt", Update(e[1], Settle($"dom_artifact_id = '{Id(g.Dom1Other)}'")), "incident_context_file_ready"),
            new("file of the wrong kind", Update(e[1], Settle($"dom_artifact_id = '{Id(g.TraceKind)}'")), "incident_context_file_ready"),
            new("file unbound", Update(e[1], Settle($"dom_artifact_id = '{Id(g.Dom1Unbound)}'")), "incident_context_file_ready"),
            new("reason kept on a linked file", Update(e[0], Settle($"dom_artifact_id = '{Id(g.Dom0)}'")), "incident_context_missing_kept"),
            new("non-file reason dropped", Update(e[2], Settle("""context_missing = '["a11y_absent","dom_absent","trace_absent"]'::jsonb""")), "incident_context_missing_kept"),
            new("new reason gained", Update(e[0], Settle($"dom_artifact_id = '{Id(g.Dom0)}', context_missing = '[\"a11y_absent\",\"trace_absent\",\"weird_code\"]'::jsonb")), "incident_context_missing_new"),
            new("complete with reasons left", Update(e[0], "context_state = 'complete', context_settled_at = now()"), "incident_context_complete"),
            new("settle time on a pending row", Update(e[0], "context_settled_at = now()"), "incident_context_settled_check"),
        ];
    }

    private static List<string> GuardPositives(GuardWorld g)
    {
        var e = g.Incidents;
        string Id(Guid id) => id.ToString("D");
        return
        [
            InsertGuardIncidentSql(g.World, g.ExtraAttempt),
            Update(e[0], $"context_state = 'partial', context_settled_at = now(), dom_artifact_id = '{Id(g.Dom0)}', context_missing = '[\"a11y_absent\",\"trace_absent\"]'::jsonb"),
            Update(e[0], $"context_state = 'complete', context_settled_at = now(), trace_artifact_id = '{Id(g.Trace0)}', dom_artifact_id = '{Id(g.Dom0)}', a11y_artifact_id = '{Id(g.A11y0)}', context_missing = '[]'::jsonb"),
            Update(e[1], $"context_state = 'partial', context_settled_at = now(), dom_artifact_id = '{Id(g.Dom1Valid)}', context_missing = '[\"a11y_absent\"]'::jsonb"),
            Update(e[3], "context_state = 'partial', context_settled_at = now()"),
        ];
    }

    private static string Update(Guid incidentId, string sets) =>
        $"update public.incident set {sets} where id = '{incidentId:D}'";

    private static string InsertGuardIncidentSql(
        World world, Guid attemptId, string extraColumn = "", string extraValue = "")
    {
        var columns = extraColumn.Length == 0 ? string.Empty : ", " + extraColumn;
        var values = extraValue.Length == 0 ? string.Empty : ", " + extraValue;
        return "insert into public.incident (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, "
            + "execution_key, engine" + columns + ") "
            + $"select gen_random_uuid(), a.org_id, '{world.Project:D}', a.run_id, a.id, a.case_id, p.case_revision_id, "
            + "a.execution_key, 'playwright'" + values + " from public.case_attempt a "
            + "join public.planned_execution p on p.org_id = a.org_id and p.run_id = a.run_id "
            + "and p.execution_key = a.execution_key "
            + $"where a.org_id = '{world.Org:D}' and a.id = '{attemptId:D}'";
    }

    private async Task<GuardWorld> SeedGuardWorldAsync()
    {
        var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var world = await StartDedicatedAsync(dedicated.Name, 6);
        var (attempts, incidents) = await RecordGuardIncidentsAsync(world);
        await SeedReadyArtifactAsync(world, 1, attempts[1], "trace");
        await SeedUploadedArtifactAsync(world, 1, "dom_snapshot");
        foreach (var index in new[] { 0, 1, 2, 4 })
        {
            (await CaptureAsync(world, incidents[index])).ShouldBe(1);
        }

        var trace0 = await SeedReadyArtifactAsync(world, 0, attempts[0], "trace");
        var dom0 = await SeedReadyArtifactAsync(world, 0, attempts[0], "dom_snapshot");
        var a11y0 = await SeedReadyArtifactAsync(world, 0, attempts[0], "a11y_snapshot");
        var dom1Valid = await SeedReadyArtifactAsync(world, 1, attempts[1], "dom_snapshot");
        var dom1NotReady = await SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[1].ExecutionKey, 1, attempts[1], "dom_snapshot", "uploaded");
        var altAttempt = await AttemptAsync(world, 1, 2, "failed");
        var dom1Other = await SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[1].ExecutionKey, 1, altAttempt, "dom_snapshot", "ready");
        var traceKind = await SeedReadyArtifactAsync(world, 1, attempts[1], "trace");
        var dom1Unbound = await SeedArtifactAsync(
            world, world.Org, world.Project, world.Plan.Executions[1].ExecutionKey, 1, null, "dom_snapshot", "ready");
        var extraAttempt = await AttemptAsync(world, 5, 1, "failed");
        await SettleGuardIncidentAsync(world, incidents[4]);
        return new(
            dedicated, world, incidents, extraAttempt, trace0, dom0, a11y0, dom1Valid, dom1NotReady, dom1Other,
            traceKind, dom1Unbound);
    }

    private async Task<(Guid[] Attempts, Guid[] Incidents)> RecordGuardIncidentsAsync(World world)
    {
        var attempts = new Guid[5];
        await SeedProducerSlotAsync(world);
        for (var i = 0; i < attempts.Length; i++)
        {
            attempts[i] = await AttemptAsync(world, i, 1, "failed");
            await InsertFinishedEventAsync(
                world, i, attempts[i], "Error: expect(locator).toBeVisible() failed",
                i == 2 ? null : ValidLocatorJson, i + 1);
        }

        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(attempts.Length);
        var incidents = new Guid[attempts.Length];
        for (var i = 0; i < attempts.Length; i++)
        {
            incidents[i] = await IncidentIdOfAttemptAsync(world, attempts[i]);
        }

        return (attempts, incidents);
    }

    private async Task SettleGuardIncidentAsync(World world, Guid incidentId)
    {
        await using var owner = await TenantScope.BeginAsync(fixture.OwnerConnectionString(world.Database));
        (await owner.ExecuteAsync(
            $"update public.incident set context_state = 'partial', context_settled_at = now() where id = '{incidentId:D}'"))
            .ShouldBe(1);
        await owner.CommitAsync();
    }
}
