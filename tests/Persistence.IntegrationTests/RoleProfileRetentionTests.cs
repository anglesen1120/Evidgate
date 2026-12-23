using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// The owner's retention sweep over the role profile tables: it removes use rows first, then versions, then
/// identities (deleting a referenced row is refused with <c>23503</c>), and never touches the shared seed
/// catalogue rows a profile or a run still names.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class RoleProfileRetentionTests
{
    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public RoleProfileRetentionTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The sweep removes uses, versions and identities in order, and both seed rows survive it.</summary>
    [Fact]
    public async Task OwnerSweep_RemovesUseThenVersionsThenIdentities_LeavesSharedSeeds()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);

        var blockedProfile = await DeleteErrorAsync(
            connection, "delete from public.role_profile where id = @id", world.Profile);
        blockedProfile.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        blockedProfile.ConstraintName.ShouldBe("role_profile_version_profile_fk");

        var blockedVersion = await DeleteErrorAsync(
            connection, "delete from public.role_profile_version where id = @id", world.Version);
        blockedVersion.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        blockedVersion.ConstraintName.ShouldBe("role_profile_use_version_fk");

        var blockedSeed = await DeleteErrorAsync(
            connection, "delete from public.role_prompt_template where id = @id", world.SeedReferenced);
        blockedSeed.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        blockedSeed.ConstraintName.ShouldBeOneOf("role_profile_seed_fk", "role_profile_use_seed_fk");

        (await ExecuteAsync(
            connection,
            "delete from public.role_profile_use where org_id = @org and project_id = @project",
            ("org", world.Org), ("project", world.Project))).ShouldBe(2, "both use rows are removed first");
        (await ExecuteAsync(
            connection,
            "delete from public.role_profile_version where project_id = @project",
            ("project", world.Project))).ShouldBe(1, "then the versions");
        (await ExecuteAsync(
            connection,
            "delete from public.role_profile where project_id = @project",
            ("project", world.Project))).ShouldBe(1, "then the identities");

        (await CountAsync(connection, "public.role_prompt_template", world.SeedReferenced))
            .ShouldBe(1, "the shared seed a profile or run named is left in place");
        (await CountAsync(connection, "public.role_prompt_template", world.SeedUnused))
            .ShouldBe(1, "the catalogue is shared and never swept");
        (await CountAsync(connection, "public.role_profile_use", world.UseCustom)).ShouldBe(0);
        (await CountAsync(connection, "public.role_profile_version", world.Version)).ShouldBe(0);
        (await CountAsync(connection, "public.role_profile", world.Profile)).ShouldBe(0);
    }

    /// <summary>The owner cannot delete a seed a cloned profile or a seed-pinned use row names; once released, the delete is allowed.</summary>
    [Fact]
    public async Task SeedReferenced_ByProfileOrUse_CannotBeDeletedByOwner()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);

        var referenced = await DeleteErrorAsync(
            connection, "delete from public.role_prompt_template where id = @id", world.SeedReferenced);
        referenced.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        referenced.ConstraintName.ShouldBeOneOf("role_profile_seed_fk", "role_profile_use_seed_fk");

        (await ExecuteAsync(connection, "delete from public.role_profile_use where id = @id", ("id", world.UseCustom)))
            .ShouldBe(1, "the custom use row goes first");
        (await ExecuteAsync(connection, "delete from public.role_profile_version where id = @id", ("id", world.Version)))
            .ShouldBe(1, "then its version");
        (await ExecuteAsync(connection, "delete from public.role_profile where id = @id", ("id", world.Profile)))
            .ShouldBe(1, "the cloned identity itself is deletable by the owner");

        var stillPinned = await DeleteErrorAsync(
            connection, "delete from public.role_prompt_template where id = @id", world.SeedReferenced);
        stillPinned.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        stillPinned.ConstraintName.ShouldBe("role_profile_use_seed_fk");

        (await ExecuteAsync(connection, "delete from public.role_profile_use where id = @id", ("id", world.UseSeed)))
            .ShouldBe(1, "the seed-pinned use row is removed first");

        (await ExecuteAsync(connection, "delete from public.role_prompt_template where id = @id", ("id", world.SeedReferenced)))
            .ShouldBe(1, "with no reference left the owner may delete the seed");
        (await ExecuteAsync(connection, "delete from public.role_prompt_template where id = @id", ("id", world.SeedUnused)))
            .ShouldBe(1, "an unreferenced shared seed is deletable by the owner");

        (await CountAsync(connection, "public.role_prompt_template", world.SeedReferenced)).ShouldBe(0);
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid Member, Guid SeedReferenced, Guid SeedUnused,
        Guid Profile, Guid Version, Guid UseCustom, Guid UseSeed);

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
        var seedReferenced = Guid.CreateVersion7();
        var seedUnused = Guid.CreateVersion7();
        var profile = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var useCustom = Guid.CreateVersion7();
        var useSeed = Guid.CreateVersion7();

        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", project), ("org_id", org), ("name", "Project"), ("slug", Slug("prj")));
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", $"m-{member:N}"[..12] + "@example.test"));

        await InsertSeedAsync(connection, seedReferenced, "probe-role");
        await InsertSeedAsync(connection, seedUnused, "probe-unused");
        await SeedProfileRowsAsync(connection, org, project, member, seedReferenced, profile, version, useCustom, useSeed);

        return new World(org, project, member, seedReferenced, seedUnused, profile, version, useCustom, useSeed);
    }

    private static async Task SeedProfileRowsAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid member, Guid seedReferenced,
        Guid profile, Guid version, Guid useCustom, Guid useSeed)
    {
        await ExecuteAsync(
            connection,
            """
            insert into public.role_profile
                (id, org_id, project_id, seed_code, seed_version, seed_output_kind, seed_locale)
            values (@id, @org_id, @project_id, 'probe-role', 1, 'checklist', 'en')
            """,
            ("id", profile), ("org_id", org), ("project_id", project));
        await ExecuteAsync(
            connection,
            """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, content_hash, author_membership_id)
            values (@id, @org_id, @project_id, @profile_id, 1, '{}'::jsonb, @content_hash, @author)
            """,
            ("id", version), ("org_id", org), ("project_id", project), ("profile_id", profile),
            ("content_hash", Hash('a')), ("author", member));
        var customRun = await InsertGenerationAsync(connection, org, project);
        var seedRun = await InsertGenerationAsync(connection, org, project);
        await ExecuteAsync(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'custom',
                    @profile_id, @run_note_hash)
            """,
            ("id", useCustom), ("org_id", org), ("project_id", project), ("ai_run_id", customRun),
            ("profile_id", profile), ("content_hash", Hash('a')), ("run_note_hash", Hash('f')));
        await ExecuteAsync(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 seed_template_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'seed',
                    @seed_template_id, @run_note_hash)
            """,
            ("id", useSeed), ("org_id", org), ("project_id", project), ("ai_run_id", seedRun),
            ("profile_id", seedReferenced), ("content_hash", Hash('b')),
            ("seed_template_id", seedReferenced), ("run_note_hash", Hash('f')));
    }

    /// <summary>A queued generation of the project, the run a pin row must name (0148, 0163).</summary>
    private static async Task<Guid> InsertGenerationAsync(NpgsqlConnection connection, Guid org, Guid project)
    {
        var id = Guid.CreateVersion7();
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
            ("id", id), ("org_id", org), ("project_id", project), ("hash", Hash('a')),
            ("idempotency_key", "probe-" + id.ToString("N", CultureInfo.InvariantCulture)));
        return id;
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

    private static async Task<PostgresException> DeleteErrorAsync(NpgsqlConnection connection, string sql, Guid id) =>
        await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(connection, sql, ("id", id)));

    private static Task<long> CountAsync(NpgsqlConnection connection, string table, Guid id) =>
        ScalarAsync<long>(connection, $"select count(*) from {table} where id = @id", ("id", id));

    private static string Hash(char fill) => "sha256:" + new string(fill, 64);

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";

    private static async Task<int> ExecuteAsync(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(Token);
    }

    private static async Task<T> ScalarAsync<T>(
        NpgsqlConnection connection, string sql, params (string Name, object Value)[] values)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Token))!;
    }
}
