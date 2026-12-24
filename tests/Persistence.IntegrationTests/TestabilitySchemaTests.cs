using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// Migration 0187's testability snapshots: the tenant composite keys, the score/reason CHECKs, the append-only
/// guard, the app role's SELECT + INSERT only grants, the tenant policy and the owner's erase path.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class TestabilitySchemaTests
{
    private const string Counts = """{"bound": 1, "not_applicable": 0, "unbound": 0, "cases": 1, "cases_without_element_steps": 0}""";

    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public TestabilitySchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The app role holds SELECT and INSERT only; UPDATE, DELETE and TRUNCATE are refused.</summary>
    [Fact]
    public async Task AppRole_HoldsOnlySelectAndInsert_AndUpdateDeleteIsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        foreach (var privilege in new[] { "SELECT", "INSERT" })
        {
            (await ScalarAsync<bool>(owner, $"select has_table_privilege('evidgate_app', 'public.project_testability_snapshot', '{privilege}')"))
                .ShouldBeTrue($"the app role {privilege}s");
        }

        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
        {
            (await ScalarAsync<bool>(owner, $"select has_table_privilege('evidgate_app', 'public.project_testability_snapshot', '{privilege}')"))
                .ShouldBeFalse($"the app role never holds {privilege}");
        }

        (await AppErrorAsync(world.Org, "update public.project_testability_snapshot set score = 50 where id = @id", world.Snapshot))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppErrorAsync(world.Org, "delete from public.project_testability_snapshot where id = @id", world.Snapshot))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        (await AppCountAsync(world.Org)).ShouldBe(2, "the positive control: one snapshot per project");
    }

    /// <summary>No role updates a snapshot; the owner's erase path is the only delete.</summary>
    [Fact]
    public async Task Update_IsRefusedForEveryRole_AndOnlyTheOwnerDeletes()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        var update = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.project_testability_snapshot set score = 50 where id = @id", ("id", world.Snapshot)));
        update.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        update.MessageText.ShouldContain("project_testability_snapshot is append-only");

        await ExecuteAsync(owner, "delete from public.project_testability_snapshot where id = @id", ("id", world.Snapshot));
        (await ScalarAsync<long>(owner, "select count(*) from public.project_testability_snapshot where id = @id", ("id", world.Snapshot)))
            .ShouldBe(0);
        (await ScalarAsync<long>(owner, "select count(*) from public.project_testability_snapshot where id = @id", ("id", world.OtherSnapshot)))
            .ShouldBe(1, "the owner deletes the one row it names");
    }

    /// <summary>Without a tenant variable the app role sees no snapshot; another org never sees this org's row.</summary>
    [Fact]
    public async Task UnsetOrOtherTenant_ReturnsNoRows()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        (await AppCountAsync(org: null)).ShouldBe(0, "no tenant variable means no row");
        (await AppCountAsync(world.OtherOrg)).ShouldBe(1, "another tenant sees only its own row, none of this org's two");
        (await AppCountAsync(world.Org)).ShouldBe(2, "the positive control: its own two rows");
    }

    /// <summary>A score is 0..100, a null score pairs with a reason and a present score with none.</summary>
    [Fact]
    public async Task Insert_ScoreAndReasonShape_IsChecked()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        (await InsertCheckAsync(owner, SnapshotSql(world, score: 101))).ShouldBe("project_testability_snapshot_score_check");
        (await InsertCheckAsync(owner, SnapshotSql(world, score: -1))).ShouldBe("project_testability_snapshot_score_check");
        (await InsertCheckAsync(owner, SnapshotSql(world, score: null, reason: null))).ShouldBe("project_testability_snapshot_score_reason_check");
        (await InsertCheckAsync(owner, SnapshotSql(world, score: 50, reason: "no_evidence"))).ShouldBe("project_testability_snapshot_score_reason_check");
        (await InsertCheckAsync(owner, SnapshotSql(world, score: null, reason: "unavailable"))).ShouldBe("project_testability_snapshot_unavailable_reason_check");
        (await InsertCheckAsync(owner, SnapshotSql(world, formulaVersion: 0))).ShouldBe("project_testability_snapshot_formula_version_check");
        (await InsertCheckAsync(owner, SnapshotSql(world, counts: "'[]'"))).ShouldBe("project_testability_snapshot_evidence_counts_check");

        // Positive controls: both scored and unscored shapes, at the boundaries 0 and 100.
        await ExecuteAsync(owner, SnapshotSql(world, score: 0, counts: "'" + Counts + "'"));
        await ExecuteAsync(owner, SnapshotSql(world, score: 100, counts: "'" + Counts + "'"));
        await ExecuteAsync(owner, SnapshotSql(world, score: null, reason: "no_evidence"));
    }

    /// <summary>A snapshot naming a project of another org fails the composite project key.</summary>
    [Fact]
    public async Task Insert_ForeignProject_IsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, SnapshotSql(world, score: 50, projectId: world.OtherOrgProject)));
        error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        error.ConstraintName.ShouldBe("project_testability_snapshot_project_fk");
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid OtherProject, Guid OtherOrg, Guid OtherOrgProject, Guid OtherOrgSnapshot, Guid Snapshot, Guid OtherSnapshot);

    private async Task<NpgsqlConnection> OpenOwnerAsync()
    {
        _database ??= await _fixture.CreateDatabaseAsync();
        var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(_database));
        await connection.OpenAsync(Token);
        return connection;
    }

    private static async Task<World> SeedAsync(NpgsqlConnection connection)
    {
        var org = Guid.CreateVersion7();
        var otherOrg = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var otherProject = Guid.CreateVersion7();
        var otherOrgProject = Guid.CreateVersion7();
        var snapshot = Guid.CreateVersion7();
        var otherSnapshot = Guid.CreateVersion7();
        var otherOrgSnapshot = Guid.CreateVersion7();

        foreach (var (id, name) in new[] { (org, "Org"), (otherOrg, "OtherOrg") })
        {
            await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
                ("id", id), ("name", name), ("slug", Slug("org")));
        }

        foreach (var (id, owner, name) in new[]
                 {
                     (project, org, "Project"),
                     (otherProject, org, "Other"),
                     (otherOrgProject, otherOrg, "Foreign"),
                 })
        {
            await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
                ("id", id), ("org_id", owner), ("name", name), ("slug", Slug("prj")));
        }

        var world = new World(org, project, otherProject, otherOrg, otherOrgProject, otherOrgSnapshot, snapshot, otherSnapshot);
        await ExecuteAsync(connection, SnapshotSql(world, score: 50, snapshotId: snapshot));
        await ExecuteAsync(connection, SnapshotSql(world, score: 100, snapshotId: otherSnapshot, projectId: otherProject));
        await ExecuteAsync(connection, SnapshotSql(world, score: 25, snapshotId: otherOrgSnapshot, orgId: otherOrg, projectId: otherOrgProject));
        return world;
    }

    private static string SnapshotSql(
        World world,
        int? score = 50,
        string? reason = null,
        int formulaVersion = 1,
        string counts = "'" + Counts + "'",
        Guid? snapshotId = null,
        Guid? orgId = null,
        Guid? projectId = null) =>
        $"""
        insert into public.project_testability_snapshot
            (id, org_id, project_id, score, formula_version, evidence_counts, unavailable_reason)
        values ('{snapshotId ?? Guid.CreateVersion7():D}', '{orgId ?? world.Org:D}', '{projectId ?? world.Project:D}',
                {Lit(score?.ToString(CultureInfo.InvariantCulture))}, {formulaVersion}, {counts}::jsonb, {Lit(reason)})
        """;

    private static string Lit(string? value) => value is null ? "null" : "'" + value.Replace("'", "''") + "'";

    private static async Task<string?> InsertCheckAsync(NpgsqlConnection connection, string sql)
    {
        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(connection, sql));
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        return error.ConstraintName;
    }

    private static async Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }

    private async Task<long> AppCountAsync(Guid? org)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database!));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        if (org is { } value)
        {
            await using var set = new NpgsqlCommand("select set_config('evidgate.org_id', @v, true)", connection, transaction);
            set.Parameters.AddWithValue("v", value.ToString("D", CultureInfo.InvariantCulture));
            await set.ExecuteScalarAsync(Token);
        }

        await using var count = new NpgsqlCommand("select count(*) from public.project_testability_snapshot", connection, transaction);
        var result = (long)(await count.ExecuteScalarAsync(Token))!;
        await transaction.RollbackAsync(Token);
        return result;
    }

    private async Task<PostgresException> AppErrorAsync(Guid org, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database!));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var set = new NpgsqlCommand("select set_config('evidgate.org_id', @v, true)", connection, transaction))
        {
            set.Parameters.AddWithValue("v", org.ToString("D", CultureInfo.InvariantCulture));
            await set.ExecuteScalarAsync(Token);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        var error = await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token));
        await transaction.RollbackAsync(Token);
        return error;
    }

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";
}
