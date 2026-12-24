using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

// The stored fingerprint on real PostgreSQL: written with the capture, filled by the sweep, never rewritten.
public sealed partial class IncidentRecordingTests
{
    private const string ClickTimeout = "TimeoutError: locator.click: Timeout 5000ms exceeded.";

    [Fact]
    public async Task SameBreak_InTwoRuns_HasOneFingerprint_OnListAndDetail()
    {
        await using var world = await StartAsync(1);
        var again = await SiblingRunAsync(world);
        var ids = new List<Guid>();
        foreach (var (run, selector) in new[] { (world, "#row-41 > button"), (again, "#row-9977 > button") })
        {
            var attempt = await AttemptAsync(run, 0, 1, "failed");
            await SeedProducerSlotAsync(run);
            await InsertFinishedEventAsync(run, 0, attempt, ClickTimeout, CssLocator(selector), 1);
            await FreezeAsync(run, 1);
            (await RecordAsync(run, 1)).ShouldBe(1);
            var incident = await IncidentIdOfAttemptAsync(run, attempt);
            (await CaptureAsync(run, incident)).ShouldBe(1);
            ids.Add(incident);
        }

        await using var api = hosts.GrantAll(world.Database);
        using var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var page = await client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{world.Project}/incidents", TenancyApiFactory.Caller(world.Org, user));
        page.Status.ShouldBe(HttpStatusCode.OK);
        var listed = page.Body.GetProperty("items").EnumerateArray().ToDictionary(
            item => item.GetProperty("id").GetGuid(), item => item.GetProperty("fingerprint").GetString());
        listed.Keys.ShouldBe(ids, ignoreOrder: true);
        var fingerprint = listed[ids[0]].ShouldNotBeNull();
        fingerprint.ShouldStartWith("sha256:");
        listed[ids[1]].ShouldBe(fingerprint);
        page.Body.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("fingerprint_version").GetString())
            .ShouldBe(["fp1", "fp1"]);

        foreach (var id in ids)
        {
            var detail = await client.SendAsync(
                HttpMethod.Get, $"/v1/incidents/{id}", TenancyApiFactory.Caller(world.Org, user));
            detail.Status.ShouldBe(HttpStatusCode.OK);
            detail.Body.GetProperty("fingerprint").GetString().ShouldBe(fingerprint);
            detail.Body.GetProperty("fingerprint_version").GetString().ShouldBe("fp1");
        }
    }

    [Fact]
    public async Task Capture_Of_Hostile_Values_Succeeds_With_A_Version()
    {
        string[] pieces = ["[[((", "\"'", "\\\\", "1234567890", "\ud83d\ude00", "\u202e\u200f", "[data-x=\"", " >> "];
        await using var world = await StartAsync(pieces.Length);
        await SeedProducerSlotAsync(world);
        var attempts = new Guid[pieces.Length];
        for (var i = 0; i < pieces.Length; i++)
        {
            var value = string.Concat(Enumerable.Repeat(pieces[i], 512 / pieces[i].Length));
            attempts[i] = await AttemptAsync(world, i, 1, "failed");
            await InsertFinishedEventAsync(world, i, attempts[i], "Error: " + value, CssLocator(value), i + 1);
        }

        await FreezeAsync(world, 1);
        (await RecordAsync(world, 1)).ShouldBe(pieces.Length);
        for (var i = 0; i < pieces.Length; i++)
        {
            var id = await IncidentIdOfAttemptAsync(world, attempts[i]);
            (await CaptureAsync(world, id)).ShouldBe(1, $"case {i}");
            (await StoredAsync(world, id)).ShouldContain("|fp1|", customMessage: $"case {i}");
        }
    }

    [Fact]
    public async Task Backfill_Writes_What_The_Capture_Writes_And_Only_Once()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name, 3);
        var pairs = await SeedBackfillAsync(world, 3);
        var untouched = await PendingIncidentAsync(world);
        (await StoredAsync(world, pairs[2].Captured)).ShouldStartWith("-|fp1|", customMessage: "nothing to go on");

        await RunBackfillAsync(world);

        var filled = new List<string>();
        foreach (var (captured, old) in pairs)
        {
            var value = Print(await StoredAsync(world, captured));
            var after = await StoredAsync(world, old);
            Print(after).ShouldBe(value);
            after.ShouldEndWith("|fp1|3");
            filled.Add(after);
        }

        (await StoredAsync(world, untouched)).ShouldBe("-|-|1");

        await RunBackfillAsync(world);
        await RunBackfillAsync(world, new IncidentFingerprintRegistry(
            "fp2",
            new Dictionary<string, Func<IncidentFingerprintInput, string?>>(StringComparer.Ordinal)
            {
                ["fp2"] = _ => "sha256:" + new string('2', 64),
            }));

        for (var i = 0; i < pairs.Length; i++)
        {
            (await StoredAsync(world, pairs[i].Old)).ShouldBe(filled[i]);
        }

        (await StoredAsync(world, untouched)).ShouldBe("-|-|1");
    }

    [Fact]
    public async Task Backfill_Equals_The_Capture_For_Names_Masked_And_Cut_Text()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name, 3);
        var token = "gh" + "p_" + string.Concat(Enumerable.Repeat("a1B2c3", 6));
        (string Error, string? Locator)[] shapes =
        [
            (ClickTimeout, JsonSerializer.Serialize(
                new { strategy = "role", value = "button", name = "L\u01b0u ho\u00e1 \u0111\u01a1n 42", action = "click" })),
            (ClickTimeout, CssLocator($"[data-key=\"{token}\"] > .row-7")),
            ("Error: " + string.Concat(Enumerable.Repeat("row 12 ", 1400)), null),
        ];
        var pairs = await SeedBackfillAsync(world, shapes.Length, i => shapes[i]);

        // The rows really hold a name, a masked value and cut text, so the equality below covers each.
        (await ContextColumnAsync(world, pairs[0].Captured, "old_locator_name")).ShouldContain("L\u01b0u");
        (await ContextColumnAsync(world, pairs[1].Captured, "old_locator")).ShouldNotContain(token);
        (await ContextColumnAsync(world, pairs[1].Captured, "old_locator")).ShouldContain("data-key");
        (await ContextColumnAsync(world, pairs[2].Captured, "error_text_truncated::text")).ShouldBe("true");

        await RunBackfillAsync(world);

        foreach (var (captured, old) in pairs)
        {
            var value = Print(await StoredAsync(world, captured));
            value.ShouldStartWith("sha256:");
            Print(await StoredAsync(world, old)).ShouldBe(value);
        }
    }

    [Fact]
    public async Task Backfill_Fills_The_Other_Organisation_When_One_Fails_And_Fails_The_Task()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name);
        await using var other = await StartDedicatedAsync(owned.Name);
        var mine = await SeedBackfillAsync(world, 1);
        var theirs = await SeedBackfillAsync(other, 1);
        var calls = 0;
        var failingFirst = new IncidentFingerprintRegistry(
            "fp1",
            new Dictionary<string, Func<IncidentFingerprintInput, string?>>(StringComparer.Ordinal)
            {
                ["fp1"] = input => Interlocked.Increment(ref calls) == 1
                    ? throw new InvalidOperationException("synthetic failure")
                    : IncidentFingerprintV1.Compute(input),
            });

        await Should.ThrowAsync<AggregateException>(() => RunBackfillAsync(world, failingFirst));

        string[] stored = [await StoredAsync(world, mine[0].Old), await StoredAsync(other, theirs[0].Old)];
        stored.Count(row => row == "-|-|2").ShouldBe(1);
        stored.Count(row => row.EndsWith("|fp1|3", StringComparison.Ordinal)).ShouldBe(1);

        await RunBackfillAsync(world);

        (await StoredAsync(world, mine[0].Old)).ShouldEndWith("|fp1|3");
        (await StoredAsync(other, theirs[0].Old)).ShouldEndWith("|fp1|3");
    }

    [Fact]
    public async Task Backfill_Two_Workers_Write_Each_Row_Once_And_Skip_A_Held_Row()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name, 3);
        var pairs = await SeedBackfillAsync(world, 3);

        await using (var holder = await OwnerScopeAsync(world))
        {
            await holder.ScalarAsync<Guid>(
                "select id from public.incident where id = @id for update", ("id", pairs[0].Old));
            await Task.WhenAll(RunBackfillAsync(world), RunBackfillAsync(world))
                .WaitAsync(TimeSpan.FromSeconds(60), Ct);
        }

        (await StoredAsync(world, pairs[0].Old)).ShouldBe("-|-|2");
        (await StoredAsync(world, pairs[1].Old)).ShouldEndWith("|fp1|3");
        (await StoredAsync(world, pairs[2].Old)).ShouldEndWith("|fp1|3");

        await Task.WhenAll(RunBackfillAsync(world), RunBackfillAsync(world));

        foreach (var (_, old) in pairs)
        {
            (await StoredAsync(world, old)).ShouldEndWith("|fp1|3");
        }
    }

    [Fact]
    public async Task Backfill_Batch_Keeps_Its_Limit_And_Its_Organisation()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name, 3);
        await using var other = await StartDedicatedAsync(owned.Name);
        var mine = await SeedBackfillAsync(world, 3);
        var theirs = await SeedBackfillAsync(other, 1);

        await using (var caller = await ContractScope.BeginAsync(world.Api, world.Org))
        {
            var store = caller.Resolve<IIncidentContextStore>();
            (await store.LockUnfingerprintedAsync(2, Ct)).Count.ShouldBe(2);
            var all = await store.LockUnfingerprintedAsync(IncidentFingerprintBackfill.BatchSize, Ct);
            all.Select(row => row.Id).ShouldBe(mine.Select(pair => pair.Old), ignoreOrder: true);

            var value = new IncidentFingerprint("fp1", "sha256:" + new string('c', 64));
            (await store.WriteFingerprintsAsync(
                [.. mine.Select(pair => (pair.Old, value)), (theirs[0].Old, value)], Ct)).ShouldBe(3);
            await caller.CommitAsync();
        }

        (await StoredAsync(other, theirs[0].Old)).ShouldBe("-|-|2");
    }

    [Fact]
    public async Task Fingerprint_Cannot_Be_Changed_Cleared_Or_Inserted_By_Any_Role()
    {
        await using var world = await StartAsync(1);
        var pair = (await SeedBackfillAsync(world, 1))[0];
        var pending = await PendingIncidentAsync(world);
        var before = await StoredAsync(world, pair.Captured);
        var hash = "sha256:" + new string('9', 64);
        string[] rewrites =
        [
            $"fingerprint = '{hash}'",
            "fingerprint = null",
            "fingerprint = null, fingerprint_version = null",
            "fingerprint_version = 'fp2'",
        ];
        foreach (var connection in new[]
        {
            fixture.AppConnectionString(world.Database), fixture.OwnerConnectionString(world.Database),
        })
        {
            foreach (var rewrite in rewrites)
            {
                (await RefusalAsync(connection, world, $"update public.incident set {rewrite} where id = '{pair.Captured}'"))
                    .ShouldBe("23514", rewrite);
            }

            (await RefusalAsync(connection, world, $"update public.incident set fingerprint_version = 'fp1' where id = '{pending}'"))
                .ShouldBe("23514", "no context yet");
            (await RefusalAsync(connection, world, $"update public.incident set fingerprint = '{hash}' where id = '{pair.Old}'"))
                .ShouldBe("23514", "a value without a version");
            (await RefusalAsync(connection, world,
                $"update public.incident set fingerprint = 'abc', fingerprint_version = 'fp1' where id = '{pair.Old}'"))
                .ShouldBe("23514", "shape");
        }

        (await RefusalAsync(fixture.OwnerConnectionString(world.Database), world,
            $"""
            insert into public.incident
              (id, org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key, engine,
               fingerprint_version)
            select gen_random_uuid(), org_id, project_id, run_id, attempt_id, case_id, case_revision_id, execution_key,
                   engine, 'fp1'
              from public.incident where id = '{pending}'
            """)).ShouldBe("23514");
        (await StoredAsync(world, pair.Captured)).ShouldBe(before);
    }

    [Fact]
    public async Task Fingerprint_Due_Function_Is_For_The_Sweep_Role_Only()
    {
        var database = await fixture.SharedDatabaseAsync();
        foreach (var (role, expected) in new[]
        {
            ("evidgate_worker_sched", true), ("evidgate_app", false), ("evidgate_worker", false),
            ("evidgate_operator", false),
        })
        {
            (await fixture.ScalarAsync<bool>(
                database,
                $"select has_function_privilege('{role}', 'evidgate.incident_fingerprint_due(integer)', 'execute')"))
                .ShouldBe(expected, role);
        }
    }

    [Fact]
    public async Task Fingerprint_Lookup_And_Due_Rows_Use_Their_Indexes()
    {
        await using var owned = await fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartDedicatedAsync(owned.Name);
        await SeedPlanIncidentsAsync(world);
        await fixture.ExecuteAsync(
            world.Database,
            """
            update public.incident i
               set context_state = 'partial', error_class = 'timeout', context_missing = '[]'::jsonb,
                   redaction_report_hash = 'sha256:' || repeat('a', 64), content_hash = 'sha256:' || repeat('b', 64),
                   suite_revision_id = r.suite_revision_id, environment_revision_id = r.environment_revision_id
              from public.run r
             where r.org_id = i.org_id and r.id = i.run_id;
            update public.incident
               set fingerprint_version = 'fp1', fingerprint = 'sha256:' || md5(id::text) || md5(id::text)
             where extract(epoch from created_at)::bigint % 10 <> 0;
            analyze public.incident;
            """);

        var due = await ExplainAsAppAsync(
            world, IncidentContextStore.LockUnfingerprinted, ("limit", IncidentFingerprintBackfill.BatchSize));
        PlanJson.UsesIndex(PlanJson.Nodes(due), "incident_fingerprint_due").ShouldBeTrue(due);
        var lookup = await ExplainAsAppAsync(
            world,
            "select id from public.incident where org_id = @org_id and project_id = @project_id and fingerprint = @value",
            ("project_id", world.Project), ("value", "sha256:" + new string('0', 64)));
        PlanJson.UsesIndex(PlanJson.Nodes(lookup), "incident_project_fingerprint").ShouldBeTrue(lookup);
    }

    private static string CssLocator(string selector) =>
        JsonSerializer.Serialize(new { strategy = "css", value = selector, action = "click" });

    /// <summary>The fingerprint and version of a stored state, without the row version.</summary>
    private static string Print(string stored) => stored[..stored.LastIndexOf('|')];

    private Task<string> StoredAsync(World world, Guid incidentId) =>
        fixture.ScalarAsync<string>(
            world.Database,
            "select coalesce(fingerprint, '-') || '|' || coalesce(fingerprint_version, '-') || '|' || version::text "
            + $"from public.incident where id = '{incidentId:D}'");

    /// <summary>A second run of the same plan: the same cases and execution keys, as a rerun of the same tests has.</summary>
    private async Task<World> SiblingRunAsync(World world)
    {
        var run = Guid.CreateVersion7();
        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            insert into public.run
              (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
               collection_deadline_at, late_window_minutes)
            select @id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                   now() + interval '2 hours', 1440
              from public.run where org_id = @org_id and id = @own
            """,
            ("id", run), ("org_id", world.Org), ("own", world.Plan.RunId))).ShouldBe(1);
        (await owner.ExecuteAsync(
            """
            insert into public.planned_execution
              (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id)
            select gen_random_uuid(), org_id, @id, execution_key, case_revision_id, variant_hash, target_env, shard_id
              from public.planned_execution where org_id = @org_id and run_id = @own
            """,
            ("id", run), ("org_id", world.Org), ("own", world.Plan.RunId))).ShouldBe(world.Plan.Executions.Count);
        await owner.CommitAsync();
        return world with { Plan = world.Plan with { RunId = run } };
    }

    private Task<string> ContextColumnAsync(World world, Guid incidentId, string column) =>
        fixture.ScalarAsync<string>(
            world.Database, $"select {column} from public.incident where id = '{incidentId:D}'");

    /// <summary>
    /// <paramref name="count"/> failing executions in two runs: the first captured normally, the second holding the same
    /// context columns and no version, as a capture before fingerprints left it. Without a <paramref name="shape"/> the
    /// third execution, when there is one, has nothing that identifies its break.
    /// </summary>
    private async Task<(Guid Captured, Guid Old)[]> SeedBackfillAsync(
        World world, int count, Func<int, (string Error, string? Locator)>? shape = null)
    {
        shape ??= i => i == 2 ? (string.Empty, null) : (ClickTimeout, CssLocator($"#row-{i} > .cell"));
        var old = await SiblingRunAsync(world);
        await SeedProducerSlotAsync(world);
        var attempts = new (Guid Captured, Guid Old)[count];
        for (var i = 0; i < count; i++)
        {
            attempts[i] = (await AttemptAsync(world, i, 1, "failed"), await AttemptAsync(old, i, 1, "failed"));
            var (error, locator) = shape(i);
            await InsertFinishedEventAsync(world, i, attempts[i].Captured, error, locator, i + 1);
        }

        await FreezeAsync(world, 1);
        await FreezeAsync(old, 1);
        (await RecordAsync(world, 1)).ShouldBe(count);
        (await RecordAsync(old, 1)).ShouldBe(count);
        var pairs = new (Guid Captured, Guid Old)[count];
        for (var i = 0; i < count; i++)
        {
            pairs[i] = (
                await IncidentIdOfAttemptAsync(world, attempts[i].Captured),
                await IncidentIdOfAttemptAsync(old, attempts[i].Old));
            (await CaptureAsync(world, pairs[i].Captured)).ShouldBe(1);
        }

        await using var owner = await OwnerScopeAsync(world);
        (await owner.ExecuteAsync(
            """
            update public.incident t
               set (context_state, error_class, error_text, error_text_truncated, locator_strategy, old_locator,
                    old_locator_name, locator_action, suite_revision_id, environment_revision_id,
                    redaction_report_hash, context_missing, content_hash)
                 = (select s.context_state, s.error_class, s.error_text, s.error_text_truncated, s.locator_strategy,
                           s.old_locator, s.old_locator_name, s.locator_action, s.suite_revision_id,
                           s.environment_revision_id, s.redaction_report_hash, s.context_missing, s.content_hash
                      from public.incident s
                     where s.org_id = t.org_id and s.run_id = @source and s.execution_key = t.execution_key)
             where t.org_id = @org_id and t.run_id = @target
            """,
            ("source", world.Plan.RunId), ("org_id", world.Org), ("target", old.Plan.RunId))).ShouldBe(count);
        await owner.CommitAsync();
        return pairs;
    }

    /// <summary>An incident nothing has captured: no context columns, no fingerprint.</summary>
    private async Task<Guid> PendingIncidentAsync(World world)
    {
        var run = await SiblingRunAsync(world);
        var attempt = await AttemptAsync(run, 0, 1, "failed");
        await FreezeAsync(run, 1);
        (await RecordAsync(run, 1)).ShouldBe(1);
        return await IncidentIdOfAttemptAsync(run, attempt);
    }

    private async Task RunBackfillAsync(World world, IncidentFingerprintRegistry? registry = null)
    {
        await using var services = world.Api.Services.CreateAsyncScope();
        var handler = new IncidentFingerprintBackfillTaskHandler(
            new SweepRoleSource(fixture, world.Database),
            services.ServiceProvider.GetRequiredService<ITenantScopeFactory>(),
            services.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            registry ?? IncidentFingerprintRegistry.Default,
            TimeProvider.System,
            NullLogger<IncidentFingerprintBackfillTaskHandler>.Instance);
        await handler.HandleAsync(new IncidentFingerprintBackfillPayload(), null, Ct);
    }

    /// <summary>The SQL state one statement is refused with; an accepted statement fails the test, and nothing commits.</summary>
    private static async Task<string> RefusalAsync(string connection, World world, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(connection, world.Org);
        return (await scope.CaptureErrorAsync(sql)).SqlState;
    }

    private async Task<string> ExplainAsAppAsync(World world, string sql, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(world.Database), world.Org);
        return await scope.ScalarAsync<string>(
            "explain (format json) " + sql, [("org_id", world.Org), .. parameters]);
    }
}
