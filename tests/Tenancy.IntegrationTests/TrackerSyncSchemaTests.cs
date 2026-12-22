using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database side of the tracker sync table: its run claim, its checks, the connection key, its grants and
/// the two owner-side sweep definers, exercised through the app, owner and sweep roles.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncSchemaTests
{
    private const string Selection = """{"resource":"probe","query":"project = EV"}""";

    private const string InsertConnection = """
        insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
        values (@id, @org, @project, 'jira_cloud', 'probe-cipher')
        """;

    private const string InsertSync = """
        insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
        values (@org, @project, @connection, @selection::jsonb, @hash, now() + @offset::interval)
        """;

    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncSchemaTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Sync_NewRowMustBeIdle_AndIdleCannotJumpToRunning()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var connection = await LiveConnectionAsync(world);

        // A new row is born idle: queuing is an UPDATE, not an initial state.
        await using (var scope = await AppAsync(world))
        {
            var queued = await scope.CaptureErrorAsync(
                """
                insert into public.tracker_sync
                    (org_id, project_id, connection_id, selection, selection_hash, next_sync_at,
                     run_state, run_id, run_trigger, lease_until)
                values (@org, @project, @connection, '{"resource":"probe"}'::jsonb, @hash, now() + interval '1 hour',
                        'queued', @run, 'manual', now() + interval '5 minutes')
                """,
                ("org", world.Org),
                ("project", world.Project),
                ("connection", connection),
                ("hash", Hash()),
                ("run", Guid.CreateVersion7()));
            queued.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        await InsertSyncAsync(world, connection);

        // An idle row cannot jump straight to running; the claim must be queued first.
        await using (var scope = await AppAsync(world))
        {
            var direct = await scope.CaptureErrorAsync(
                """
                update public.tracker_sync
                   set run_state = 'running', run_id = @run, run_trigger = 'manual',
                       lease_until = now() + interval '5 minutes'
                 where connection_id = @connection
                """,
                ("run", Guid.CreateVersion7()),
                ("connection", connection));
            direct.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }
    }

    [Fact]
    public async Task Sync_QueueThenRun_AllowsHeartbeat_ButRefusesARunIdChange()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var connection = await LiveConnectionAsync(world);
        await InsertSyncAsync(world, connection);
        var run = Guid.CreateVersion7();

        await using (var scope = await AppAsync(world))
        {
            (await scope.ExecuteAsync(
                """
                update public.tracker_sync
                   set run_state = 'queued', run_id = @run, run_trigger = 'manual',
                       lease_until = now() + interval '5 minutes'
                 where connection_id = @connection
                """,
                ("run", run),
                ("connection", connection))).ShouldBe(1);
            (await scope.ExecuteAsync(
                "update public.tracker_sync set run_state = 'running' where connection_id = @connection",
                ("connection", connection))).ShouldBe(1);
            // A heartbeat on the same run keeps its claim.
            (await scope.ExecuteAsync(
                "update public.tracker_sync set lease_until = now() + interval '10 minutes' where connection_id = @connection",
                ("connection", connection))).ShouldBe(1);
            await scope.CommitAsync();
        }

        // A running claim never changes hands without being queued again.
        await using (var scope = await AppAsync(world))
        {
            var swap = await scope.CaptureErrorAsync(
                "update public.tracker_sync set run_id = @run where connection_id = @connection",
                ("run", Guid.CreateVersion7()),
                ("connection", connection));
            swap.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }
    }

    [Fact]
    public async Task Sync_IdentityColumns_AreImmutableEvenForTheOwner()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var connection = await LiveConnectionAsync(world);
        await InsertSyncAsync(world, connection);

        foreach (var change in new[]
        {
            "id = gen_random_uuid()",
            "org_id = gen_random_uuid()",
            "project_id = gen_random_uuid()",
            "connection_id = gen_random_uuid()",
            "created_at = created_at - interval '1 day'",
        })
        {
            await using var scope = await OwnerAsync(world);
            (await scope.CaptureErrorAsync(
                $"update public.tracker_sync set {change} where connection_id = @connection",
                ("connection", connection))).SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }
    }

    [Fact]
    public async Task Sync_SelectionAndClaimChecks_RefuseMalformedRows()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        var connection = await LiveConnectionAsync(world);

        await using (var scope = await AppAsync(world))
        {
            (await scope.CaptureErrorAsync(InsertSync, SyncArguments(world, connection, selection: "[]")))
                .ConstraintName.ShouldBe("tracker_sync_selection_check");
        }

        await using (var scope = await AppAsync(world))
        {
            (await scope.CaptureErrorAsync(InsertSync, SyncArguments(world, connection, hash: "sha256:short")))
                .ConstraintName.ShouldBe("tracker_sync_selection_hash_check");
        }

        await InsertSyncAsync(world, connection);
        await using (var scope = await AppAsync(world))
        {
            // A queued run needs all three claim columns; a half claim is refused by the CHECK.
            var half = await scope.CaptureErrorAsync(
                """
                update public.tracker_sync
                   set run_state = 'queued', run_id = @run, run_trigger = 'manual'
                 where connection_id = @connection
                """,
                ("run", Guid.CreateVersion7()),
                ("connection", connection));
            half.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            half.ConstraintName.ShouldBe("tracker_sync_claim_check");
        }
    }

    [Fact]
    public async Task Sync_ConnectionMustBelongToTheSameProjectAndTenant()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        await using var other = await RequirementTestWorld.StartAsync(_fixture);
        var connection = await LiveConnectionAsync(world);

        await using (var scope = await AppAsync(world))
        {
            (await scope.CaptureErrorAsync(InsertSync, SyncArguments(world, connection, project: world.OtherProject)))
                .SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        }

        await using (var scope = await AppAsync(other))
        {
            (await scope.CaptureErrorAsync(InsertSync, SyncArguments(other, connection)))
                .SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        }

        // Positive control: the connection's own project and tenant are accepted.
        await using (var scope = await AppAsync(world))
        {
            (await scope.ExecuteAsync(InsertSync, SyncArguments(world, connection))).ShouldBe(1);
        }
    }

    [Fact]
    public async Task Sync_RLS_HidesAnotherTenantAndNoTenantSeesNothing()
    {
        await using var world = await RequirementTestWorld.StartAsync(_fixture);
        await using var other = await RequirementTestWorld.StartAsync(_fixture);
        var ownConnection = await LiveConnectionAsync(world);
        var otherConnection = await LiveConnectionAsync(other);
        await InsertSyncAsync(world, ownConnection);
        await InsertSyncAsync(other, otherConnection);

        await using (var scope = await AppAsync(world))
        {
            (await scope.ScalarAsync<long>(
                "select count(*) from public.tracker_sync where connection_id = @id", ("id", ownConnection))).ShouldBe(1);
            (await scope.ScalarAsync<long>(
                "select count(*) from public.tracker_sync where connection_id = @id", ("id", otherConnection))).ShouldBe(0);
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database)))
        {
            (await scope.ScalarAsync<long>(
                "select count(*) from public.tracker_sync where connection_id in (@own, @other)",
                ("own", ownConnection),
                ("other", otherConnection))).ShouldBe(0);
        }

        // The owner policy is the erasure path: both tenants' rows are visible there.
        await using (var owner = await OwnerAsync(world))
        {
            (await owner.ScalarAsync<long>(
                "select count(*) from public.tracker_sync where connection_id in (@own, @other)",
                ("own", ownConnection),
                ("other", otherConnection))).ShouldBe(2);
        }
    }

    [Fact]
    public async Task Sync_AppRole_HoldsNoDelete_AndTheOtherRolesHoldNothing()
    {
        var database = await _fixture.SharedDatabaseAsync();
        (await _fixture.HasTablePrivilegeAsync(database, "evidgate_app", "tracker_sync", "SELECT")).ShouldBeTrue();
        (await _fixture.HasTablePrivilegeAsync(database, "evidgate_app", "tracker_sync", "INSERT")).ShouldBeTrue();
        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
        {
            (await _fixture.HasTablePrivilegeAsync(database, "evidgate_app", "tracker_sync", privilege))
                .ShouldBeFalse($"evidgate_app {privilege} on tracker_sync");
        }

        foreach (var column in new[]
        {
            "selection", "selection_hash", "run_id", "run_state", "run_trigger", "lease_until", "next_sync_at",
            "scan_started_at", "scan_cursor", "scan_pending", "scan_counts", "last_finished_at", "last_completed_at",
            "last_outcome", "last_reason", "last_counts",
        })
        {
            (await _fixture.ScalarAsync<bool>(database, ColumnUpdate(column))).ShouldBeTrue(column);
        }

        foreach (var column in new[] { "id", "org_id", "project_id", "connection_id", "created_at", "updated_at", "version" })
        {
            (await _fixture.ScalarAsync<bool>(database, ColumnUpdate(column))).ShouldBeFalse(column);
        }

        foreach (var role in new[] { "evidgate_operator", "evidgate_worker_sched" })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT", "UPDATE", "DELETE" })
            {
                (await _fixture.HasTablePrivilegeAsync(database, role, "tracker_sync", privilege))
                    .ShouldBeFalse($"{role} {privilege} on tracker_sync");
            }
        }

        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database)))
        {
            (await scope.CaptureErrorAsync("delete from public.tracker_sync where false"))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [Fact]
    public async Task Sync_Definers_GrantExecuteOnlyToTheSweepRole()
    {
        var database = await _fixture.SharedDatabaseAsync();
        string[] signatures =
        [
            "evidgate.tracker_sync_due(timestamptz, uuid, integer)",
            "evidgate.tracker_consent_sweep(integer)",
        ];

        foreach (var signature in signatures)
        {
            foreach (var role in new[] { "evidgate_worker_sched", "evidgate_app", "evidgate_operator" })
            {
                var expected = string.Equals(role, "evidgate_worker_sched", StringComparison.Ordinal);
                (await _fixture.ScalarAsync<bool>(
                    database,
                    $"select has_function_privilege('{role}', '{signature}', 'EXECUTE')"))
                    .ShouldBe(expected, $"{role} on {signature}");
            }
        }

        foreach (var call in new[]
        {
            "select count(*) from evidgate.tracker_sync_due(null, null, 10)",
            "select evidgate.tracker_consent_sweep(10)",
        })
        {
            await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database));
            (await scope.CaptureErrorAsync(call)).SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [Fact]
    public async Task Sync_DueDefiner_ReturnsDueConnectionsToTheSweepRole_AndRefusesTableRead()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        var seeded = await SeedDedicatedWorldAsync(dedicated, due: true);

        await using var sweep = await OpenSweepAsync(seeded.Database);
        await using (var due = sweep.CreateCommand())
        {
            due.CommandText = "select count(*) from evidgate.tracker_sync_due(null, null, 1000) where connection_id = @id";
            due.Parameters.AddWithValue("id", seeded.Connection);
            ((long)(await due.ExecuteScalarAsync(TestContext.Current.CancellationToken))!)
                .ShouldBe(1L, "a due active connection with an idle sync row is returned across tenants");
        }

        // The sweep role reaches the table only through the two definers.
        await using (var denied = sweep.CreateCommand())
        {
            denied.CommandText = "select count(*) from public.tracker_sync";
            var refused = await Should.ThrowAsync<PostgresException>(() =>
                denied.ExecuteScalarAsync(TestContext.Current.CancellationToken));
            refused.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [Fact]
    public async Task Sync_ConsentSweepDefiner_RemovesOnlyLongExpiredStates()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        var seeded = await SeedDedicatedWorldAsync(dedicated, due: false);
        var expiredId = Guid.CreateVersion7();
        var liveId = Guid.CreateVersion7();

        // Expiry demands expires_at > created_at, so the expired state starts in the past.
        await _fixture.ExecuteAsync(
            seeded.Database,
            $"""
            insert into public.tracker_oauth_state
                (id, org_id, project_id, user_id, provider, state_hash, redirect_uri, expires_at, created_at)
            values ('{expiredId:D}', '{seeded.Org:D}', '{seeded.Project:D}', '{seeded.User:D}', 'jira_cloud',
                    decode(repeat('ab', 32), 'hex'), 'https://app.example.test/callback',
                    now() - interval '2 days', now() - interval '3 days'),
                   ('{liveId:D}', '{seeded.Org:D}', '{seeded.Project:D}', '{seeded.User:D}', 'jira_cloud',
                    decode(repeat('cd', 32), 'hex'), 'https://app.example.test/callback',
                    now() + interval '10 minutes', now());
            """);

        await using (var sweep = await OpenSweepAsync(seeded.Database))
        {
            await using var consent = sweep.CreateCommand();
            consent.CommandText = "select evidgate.tracker_consent_sweep(100)";
            ((int)(await consent.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).ShouldBeGreaterThanOrEqualTo(1);
        }

        (await _fixture.ScalarAsync<long>(
            seeded.Database, $"select count(*) from public.tracker_oauth_state where id = '{expiredId:D}'"))
            .ShouldBe(0, "the sweep removes the expired consent state");
        (await _fixture.ScalarAsync<long>(
            seeded.Database, $"select count(*) from public.tracker_oauth_state where id = '{liveId:D}'"))
            .ShouldBe(1, "a live consent state is untouched");
    }

    private async Task<(string Database, Guid Org, Guid Project, Guid Connection, Guid User)> SeedDedicatedWorldAsync(
        DedicatedDatabase dedicated,
        bool due)
    {
        var database = dedicated.Name;
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var connection = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var nextSyncAt = due ? "now() - interval '1 hour'" : "now() + interval '1 hour'";
        await _fixture.ExecuteAsync(
            database,
            $"""
            insert into public.organization (id, name, slug) values ('{org:D}', 'acme', 'acme-{org:N}');
            insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'p', 'p-{project:N}');
            insert into public."user" (id, email) values ('{user:D}', 'u-{user:N}@example.test');
            insert into public.tracker_connection (id, org_id, project_id, provider, access_token_cipher)
            values ('{connection:D}', '{org:D}', '{project:D}', 'jira_cloud', 'probe-cipher');
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values ('{org:D}', '{project:D}', '{connection:D}', jsonb_build_object('resource', 'probe'),
                    'sha256:{new string('a', 64)}', {nextSyncAt});
            """);
        return (database, org, project, connection, user);
    }

    private async Task<NpgsqlConnection> OpenSweepAsync(string database)
    {
        var connection = await _fixture.OpenSuperuserAsync(database);
        await using var switchRole = connection.CreateCommand();
        switchRole.CommandText = "set role evidgate_worker_sched";
        await switchRole.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private static string Hash(char fill = 'a') => "sha256:" + new string(fill, 64);

    private static string ColumnUpdate(string column) =>
        $"select has_column_privilege('evidgate_app', 'public.tracker_sync', '{column}', 'UPDATE')";

    private static (string Name, object Value)[] SyncArguments(
        RequirementTestWorld world,
        Guid connection,
        Guid? project = null,
        string selection = Selection,
        string? hash = null,
        string offset = "1 hour") =>
    [
        ("org", world.Org),
        ("project", project ?? world.Project),
        ("connection", connection),
        ("selection", selection),
        ("hash", hash ?? Hash()),
        ("offset", offset),
    ];

    private Task<TenantScope> AppAsync(RequirementTestWorld world) =>
        TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);

    private Task<TenantScope> OwnerAsync(RequirementTestWorld world) =>
        TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org);

    private async Task<Guid> LiveConnectionAsync(RequirementTestWorld world)
    {
        var id = Guid.CreateVersion7();
        await using (var scope = await AppAsync(world))
        {
            (await scope.ExecuteAsync(InsertConnection, ("id", id), ("org", world.Org), ("project", world.Project))).ShouldBe(1);
            await scope.CommitAsync();
        }

        return id;
    }

    private async Task InsertSyncAsync(
        RequirementTestWorld world,
        Guid connection,
        string offset = "1 hour",
        bool commit = true)
    {
        await using var scope = await AppAsync(world);
        (await scope.ExecuteAsync(InsertSync, SyncArguments(world, connection, offset: offset))).ShouldBe(1);
        if (commit)
        {
            await scope.CommitAsync();
        }
    }
}
