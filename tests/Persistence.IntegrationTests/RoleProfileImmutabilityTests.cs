using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// The append-only guard of the role profile tables: UPDATE raises <c>23514</c> for every role (the owner
/// included), the app role cannot update or delete an identity or version at all, and the owner may delete a
/// row once nothing references it.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class RoleProfileImmutabilityTests
{
    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public RoleProfileImmutabilityTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The guard refuses UPDATE on every one of the four tables for the owner role too.</summary>
    [Fact]
    public async Task OwnerUpdate_IsRefused_ByTheGuard_OnEveryTable()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);

        var statements = new (string Table, Guid Id)[]
        {
            ("public.role_profile", world.Profile),
            ("public.role_profile_version", world.Version),
            ("public.role_profile_use", world.Use),
            ("public.role_prompt_template", world.SeedId),
        };

        foreach (var (table, id) in statements)
        {
            var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
                connection, $"update {table} set created_at = created_at where id = @id", ("id", id)));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, $"{table} refuses every UPDATE");
            error.MessageText.ShouldContain("role_profile_immutable");
        }
    }

    /// <summary>The app role holds neither UPDATE nor DELETE on an identity, a version or a use row.</summary>
    [Fact]
    public async Task AppRole_CannotUpdateOrDelete_IdentityOrVersions()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedWorldAsync(owner);

        (await AppCountAsync(world.Org, "select count(*) from public.role_profile"))
            .ShouldBe(2, "the app role reads both seeded identities — the positive control");
        (await AppCountAsync(world.Org, "select count(*) from public.role_profile_use"))
            .ShouldBe(1, "the app role reads the seeded use row — the positive control");

        var statements = new (string Table, Guid Id)[]
        {
            ("public.role_profile", world.Profile),
            ("public.role_profile_version", world.Version),
            ("public.role_profile_use", world.Use),
        };

        foreach (var (table, id) in statements)
        {
            var update = await AppErrorAsync(world.Org, $"update {table} set created_at = created_at where id = @id", id);
            update.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: app UPDATE is revoked");

            var delete = await AppErrorAsync(world.Org, $"delete from {table} where id = @id", id);
            delete.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, $"{table}: app DELETE is revoked");
        }

        (await AppCountAsync(world.Org, "select count(*) from public.role_profile_version"))
            .ShouldBe(1, "nothing was removed");
    }

    /// <summary>The owner deletes a use row, its version, its identity, an unused identity and an unused seed, in reference order.</summary>
    [Fact]
    public async Task OwnerDelete_IsAllowed_OnceNothingReferencesTheRow()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);

        (await ExecuteAsync(connection, "delete from public.role_profile_use where id = @id", ("id", world.Use))).ShouldBe(1);
        (await ExecuteAsync(connection, "delete from public.role_profile_version where id = @id", ("id", world.Version))).ShouldBe(1);
        (await ExecuteAsync(connection, "delete from public.role_profile where id = @id", ("id", world.Profile))).ShouldBe(1);
        (await ExecuteAsync(connection, "delete from public.role_profile where id = @id", ("id", world.UnusedProfile))).ShouldBe(1);
        (await ExecuteAsync(connection, "delete from public.role_prompt_template where id = @id", ("id", world.UnusedSeed))).ShouldBe(1);

        var leftovers = new[]
        {
            ("public.role_profile", world.Profile),
            ("public.role_profile_version", world.Version),
            ("public.role_profile_use", world.Use),
            ("public.role_prompt_template", world.UnusedSeed),
        };
        foreach (var (table, id) in leftovers)
        {
            (await ScalarAsync<long>(connection, $"select count(*) from {table} where id = @id", ("id", id)))
                .ShouldBe(0, $"{table}: the owner delete is effective");
        }
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid Member, Guid SeedId, Guid UnusedSeed,
        Guid Profile, Guid Version, Guid Use, Guid UnusedProfile);

    private async Task<NpgsqlConnection> OpenOwnerAsync()
    {
        _database ??= await _fixture.CreateDatabaseAsync();
        var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(_database));
        await connection.OpenAsync(Token);
        return connection;
    }

    private static async Task<World> SeedWorldAsync(NpgsqlConnection connection)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var seed = Guid.CreateVersion7();
        var unusedSeed = Guid.CreateVersion7();
        var profile = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var use = Guid.CreateVersion7();
        var unusedProfile = Guid.CreateVersion7();

        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", project), ("org_id", org), ("name", "Project"), ("slug", Slug("prj")));
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", $"m-{member:N}"[..12] + "@example.test"));

        await InsertSeedAsync(connection, seed, "probe-role");
        await InsertSeedAsync(connection, unusedSeed, "probe-unused");

        await ExecuteAsync(connection, "insert into public.role_profile (id, org_id, project_id) values (@id, @org_id, @project_id)",
            ("id", profile), ("org_id", org), ("project_id", project));
        await ExecuteAsync(connection, "insert into public.role_profile (id, org_id, project_id) values (@id, @org_id, @project_id)",
            ("id", unusedProfile), ("org_id", org), ("project_id", project));
        await ExecuteAsync(
            connection,
            """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, content_hash, author_membership_id)
            values (@id, @org_id, @project_id, @profile_id, 1, '{}'::jsonb, @content_hash, @author)
            """,
            ("id", version), ("org_id", org), ("project_id", project), ("profile_id", profile),
            ("content_hash", Hash('a')), ("author", member));
        var generation = Guid.CreateVersion7();
        await ExecuteAsync(
            connection,
            """
            insert into public.authoring_generation
                (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
                 output_kind, output_schema_version, prompt_version, model_tier, model, input_hash, cache_key,
                 idempotency_key, request_hash)
            values (@id, @org_id, @project_id, 'checklist', '[]'::jsonb, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb,
                    'checklist', 'v1', 'v1', 'small', 'model-a', @hash, @hash, @idempotency_key, @hash)
            """,
            ("id", generation), ("org_id", org), ("project_id", project), ("hash", Hash('a')),
            ("idempotency_key", "probe-" + generation.ToString("N", CultureInfo.InvariantCulture)));
        await ExecuteAsync(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'custom',
                    @profile_id, @run_note_hash)
            """,
            ("id", use), ("org_id", org), ("project_id", project), ("ai_run_id", generation),
            ("profile_id", profile), ("content_hash", Hash('a')), ("run_note_hash", Hash('f')));

        return new World(org, project, member, seed, unusedSeed, profile, version, use, unusedProfile);
    }

    private static Task<int> InsertSeedAsync(NpgsqlConnection connection, Guid id, string code) =>
        ExecuteAsync(
            connection,
            """
            insert into public.role_prompt_template
                (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
            values (@id, @code, 1, 'checklist', 'en', 'seed body', '{}'::jsonb, @content_hash, 'probe source')
            """,
            ("id", id), ("code", code), ("content_hash", Hash('b')));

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
        return await Should.ThrowAsync<PostgresException>(() =>
            ExecuteAsync(connection, transaction, sql, ("id", id)));
    }

    private static async Task SetOrgAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid org) =>
        await ScalarAsync<string>(
            connection, transaction, "select set_config('evidgate.org_id', @v, true)",
            ("v", org.ToString("D", CultureInfo.InvariantCulture)));

    private static string Hash(char fill) => "sha256:" + new string(fill, 64);

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] values) =>
        await ExecuteAsync(connection, transaction: null, sql, values);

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

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] values) =>
        await ScalarAsync<T>(connection, transaction: null, sql, values);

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
