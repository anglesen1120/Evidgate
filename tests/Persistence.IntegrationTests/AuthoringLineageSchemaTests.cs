using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// Migration 0150's append-only lineage guard and composite item foreign keys: no role updates a row (the owner
/// included), the app role cannot delete, and a cross-project item id is refused by its tenant composite key.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class AuthoringLineageSchemaTests
{
    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public AuthoringLineageSchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The immutability trigger refuses UPDATE for every role, the owner included.</summary>
    [Fact]
    public async Task Update_IsRefused_ByTheTrigger_ForOwnerAndAppRole()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner, withLineage: true);

        var byOwner = await Should.ThrowAsync<PostgresException>(() =>
            ExecuteAsync(owner, "update public.checklist_item_lineage set created_at = created_at where id = @id", ("id", world.Lineage)));
        byOwner.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        byOwner.MessageText.ShouldContain("checklist_item_lineage is append-only");

        var byApp = await AppErrorAsync(world.Org, "update public.checklist_item_lineage set created_at = created_at where id = @id", world.Lineage);
        byApp.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, "the app role holds no UPDATE grant");
        (await ScalarAsync<long>(owner, "select count(*) from public.checklist_item_lineage where id = @id", ("id", world.Lineage))).ShouldBe(1);
    }

    /// <summary>The app role holds SELECT and INSERT but no DELETE; a row it reads cannot be removed.</summary>
    [Fact]
    public async Task AppRole_CannotDelete_AndStillReadsItsRow()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner, withLineage: true);

        var byApp = await AppErrorAsync(world.Org, "delete from public.checklist_item_lineage where id = @id", world.Lineage);
        byApp.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, "the app role holds no DELETE grant");

        (await AppCountAsync(world.Org, "select count(*) from public.checklist_item_lineage")).ShouldBe(1, "the positive control: the row is visible and nothing was removed");
        (await ScalarAsync<long>(owner, "select count(*) from public.checklist_item_lineage where id = @id", ("id", world.Lineage))).ShouldBe(1);
    }

    /// <summary>A lineage row naming an item of another project fails its composite item foreign key.</summary>
    [Fact]
    public async Task Insert_CrossProjectItemId_FailsTheCompositeForeignKey()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner, withLineage: false);

        var fromForeign = await Should.ThrowAsync<PostgresException>(() => InsertLineageAsync(
            owner, world, world.ForeignItem, world.ToItem));
        fromForeign.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        fromForeign.ConstraintName.ShouldBe("checklist_item_lineage_from_fk");

        var toForeign = await Should.ThrowAsync<PostgresException>(() => InsertLineageAsync(
            owner, world, world.FromItem, world.ForeignItem));
        toForeign.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        toForeign.ConstraintName.ShouldBe("checklist_item_lineage_to_fk");

        (await ScalarAsync<long>(owner, "select count(*) from public.checklist_item_lineage where org_id = @org", ("org", world.Org))).ShouldBe(0);
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid OtherProject, Guid Member,
        Guid FromItem, Guid ToItem, Guid ForeignItem, Guid ToItemOther, Guid Change, Guid Lineage);

    private async Task<NpgsqlConnection> OpenOwnerAsync()
    {
        _database ??= await _fixture.CreateDatabaseAsync();
        var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(_database));
        await connection.OpenAsync(Token);
        return connection;
    }

    private static async Task<World> SeedAsync(NpgsqlConnection connection, bool withLineage)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var otherProject = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var fromItem = Guid.CreateVersion7();
        var toItem = Guid.CreateVersion7();
        var foreignItem = Guid.CreateVersion7();
        var toItemOther = Guid.CreateVersion7();
        var change = Guid.CreateVersion7();
        var lineage = Guid.CreateVersion7();

        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", project), ("org_id", org), ("name", "Project"), ("slug", Slug("prj")));
        await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", otherProject), ("org_id", org), ("name", "Other"), ("slug", Slug("oth")));
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", Email("m")));

        await InsertItemAsync(connection, org, project, fromItem, "From");
        await InsertItemAsync(connection, org, project, toItem, "To");
        await InsertItemAsync(connection, org, otherProject, toItemOther, "Other target");
        await InsertItemAsync(connection, org, otherProject, foreignItem, "Foreign");

        await ExecuteAsync(
            connection,
            """
            insert into public.authoring_change
                (id, org_id, project_id, target_id, change_type, payload, base_version, affected_versions, author_membership_id)
            values (@id, @org_id, @project_id, @target_id, 'comment', '{"body":"probe"}'::jsonb, 1,
                    jsonb_build_object(@target_id::text, 1), @author)
            """,
            ("id", change), ("org_id", org), ("project_id", project), ("target_id", toItem), ("author", member));

        if (withLineage)
        {
            await InsertLineageAsync(connection, new World(org, project, otherProject, member, fromItem, toItem, foreignItem, toItemOther, change, lineage), fromItem, toItem, lineage);
        }

        return new World(org, project, otherProject, member, fromItem, toItem, foreignItem, toItemOther, change, lineage);
    }

    private static Task<int> InsertLineageAsync(NpgsqlConnection connection, World world, Guid fromItem, Guid toItem) =>
        InsertLineageAsync(connection, world, fromItem, toItem, Guid.CreateVersion7());

    private static Task<int> InsertLineageAsync(NpgsqlConnection connection, World world, Guid fromItem, Guid toItem, Guid id) =>
        ExecuteAsync(
            connection,
            """
            insert into public.checklist_item_lineage
                (id, org_id, project_id, from_item_id, to_item_id, relation, change_id, batch_id)
            values (@id, @org_id, @project_id, @from_item_id, @to_item_id, 'merged_into', @change_id, @batch_id)
            """,
            ("id", id), ("org_id", world.Org), ("project_id", world.Project),
            ("from_item_id", fromItem), ("to_item_id", toItem),
            ("change_id", world.Change), ("batch_id", Guid.CreateVersion7()));

    private static async Task InsertItemAsync(NpgsqlConnection connection, Guid org, Guid project, Guid item, string title)
    {
        var node = Guid.CreateVersion7();
        await ExecuteAsync(
            connection,
            """
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values (@id, @org_id, @project_id, null, 'module', @title,
                    (select count(*)::int from public.feature_node where org_id = @org_id and project_id = @project_id))
            """,
            ("id", node), ("org_id", org), ("project_id", project), ("title", title));
        await ExecuteAsync(
            connection,
            """
            insert into public.checklist_item
                (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values (@id, @org_id, @project_id, @feature_node_id, @title, 'high', 'active', 'manual', 0)
            """,
            ("id", item), ("org_id", org), ("project_id", project), ("feature_node_id", node), ("title", title));
    }

    private async Task<long> AppCountAsync(Guid org, string sql)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database!));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await SetOrgAsync(connection, transaction, org);
        var count = await ScalarAsync<long>(connection, transaction, sql);
        await transaction.RollbackAsync(Token);
        return count;
    }

    private async Task<PostgresException> AppErrorAsync(Guid org, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database!));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await SetOrgAsync(connection, transaction, org);
        return await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(connection, transaction, sql, ("id", id)));
    }

    private static async Task SetOrgAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid org) =>
        await ScalarAsync<string>(
            connection, transaction, "select set_config('evidgate.org_id', @v, true)",
            ("v", org.ToString("D", CultureInfo.InvariantCulture)));

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";

    private static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";

    private static Task<int> ExecuteAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] values) =>
        ExecuteAsync(connection, transaction: null, sql, values);

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }
        return await command.ExecuteNonQueryAsync(Token);
    }

    private static Task<T> ScalarAsync<T>(NpgsqlConnection connection, string sql, params (string Name, object Value)[] values) =>
        ScalarAsync<T>(connection, transaction: null, sql, values);

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }
        return (T)(await command.ExecuteScalarAsync(Token))!;
    }
}
