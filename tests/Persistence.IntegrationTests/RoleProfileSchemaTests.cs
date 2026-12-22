using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// The role profile schema as the migration leaves it: all four tables under ENABLE + FORCE row level
/// security with explicit role-scoped policies, the catalogue select-only for the app role, the app role
/// without INSERT on the use table, the composite tenant keys refusing cross-org and cross-project rows,
/// and zero rows for the tenant tables when no org is set.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class RoleProfileSchemaTests
{
    private static readonly string[] AllTables =
        ["role_prompt_template", "role_profile", "role_profile_version", "role_profile_use"];

    private static readonly string[] TenantTables =
        ["role_profile", "role_profile_version", "role_profile_use"];

    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public RoleProfileSchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Every table is ENABLE + FORCE, every policy names its role, and the tenant policies carry the org predicate.</summary>
    [Fact]
    public async Task Tables_CarryForcedRls_WithRoleScopedPolicies()
    {
        await using var connection = await OpenOwnerAsync();

        (await ScalarAsync<long>(
            connection,
            """
            select count(*) from pg_class c
              join pg_namespace n on n.oid = c.relnamespace
             where n.nspname = 'public' and c.relname::text = any(@tables)
               and c.relrowsecurity and c.relforcerowsecurity
            """,
            ("tables", AllTables))).ShouldBe(4, "every table is ENABLE + FORCE row level security");

        (await ScalarAsync<long>(
            connection,
            """
            select count(*) from pg_policies
             where schemaname = 'public' and tablename::text = any(@tables)
               and (roles = '{public}' or cardinality(roles) = 0)
            """,
            ("tables", AllTables))).ShouldBe(0, "a policy always names its role");

        (await ScalarAsync<long>(
            connection,
            """
            select count(*) from pg_policies
             where schemaname = 'public' and tablename::text = any(@tables)
               and 'evidgate_owner' = any(roles)
            """,
            ("tables", AllTables))).ShouldBeGreaterThanOrEqualTo(
            4, "each table carries an owner policy so the owner sweeps read through FORCE");

        (await ScalarAsync<long>(
            connection,
            """
            select count(*) from pg_policies
             where schemaname = 'public' and tablename::text = any(@tenants)
               and 'evidgate_app' = any(roles) and cmd = 'ALL'
               and qual like '%evidgate.current_org_id()%'
               and with_check like '%evidgate.current_org_id()%'
            """,
            ("tenants", TenantTables))).ShouldBe(3, "each tenant table scopes both USING and WITH CHECK to the org");

    }

    /// <summary>The catalogue reads for every org and denies each app write command explicitly.</summary>
    [Fact]
    public async Task Catalogue_ReadPolicyAndWriteDenials_AreRoleScoped()
    {
        await using var connection = await OpenOwnerAsync();

        (await ScalarAsync<long>(
            connection,
            """
            select count(*) from pg_policies
             where schemaname = 'public' and tablename = 'role_prompt_template'
               and 'evidgate_app' = any(roles) and cmd = 'SELECT' and qual = 'true'
            """)).ShouldBe(1, "the catalogue is readable by every org");

        (await ScalarAsync<long>(
            connection,
            """
            select count(*) from pg_policies
             where schemaname = 'public' and tablename = 'role_prompt_template'
               and 'evidgate_app' = any(roles) and cmd in ('INSERT', 'UPDATE', 'DELETE')
               and (qual is null or qual = 'false') and (with_check is null or with_check = 'false')
            """)).ShouldBe(3, "the catalogue carries one denial per app write command");
    }

    /// <summary>The catalogue is SELECT-only for the app role and ships the seed library; the app role inserts identities and versions but not use rows.</summary>
    [Fact]
    public async Task AppGrants_KeepCatalogueReadOnly_AndUseTableSelectOnly()
    {
        await using var connection = await OpenOwnerAsync();

        (await HasPrivilegeAsync(connection, "evidgate_app", "public.role_prompt_template", "SELECT")).ShouldBeTrue();
        foreach (var privilege in new[] { "INSERT", "UPDATE", "DELETE" })
        {
            (await HasPrivilegeAsync(connection, "evidgate_app", "public.role_prompt_template", privilege))
                .ShouldBeFalse($"the catalogue refuses app {privilege}");
        }

        foreach (var table in new[] { "public.role_profile", "public.role_profile_version" })
        {
            (await HasPrivilegeAsync(connection, "evidgate_app", table, "SELECT")).ShouldBeTrue();
            (await HasPrivilegeAsync(connection, "evidgate_app", table, "INSERT")).ShouldBeTrue();
            (await HasPrivilegeAsync(connection, "evidgate_app", table, "UPDATE")).ShouldBeFalse();
            (await HasPrivilegeAsync(connection, "evidgate_app", table, "DELETE")).ShouldBeFalse();
        }

        (await HasPrivilegeAsync(connection, "evidgate_app", "public.role_profile_use", "SELECT")).ShouldBeTrue();
        foreach (var privilege in new[] { "INSERT", "UPDATE", "DELETE" })
        {
            (await HasPrivilegeAsync(connection, "evidgate_app", "public.role_profile_use", privilege))
                .ShouldBeFalse($"the app role holds no {privilege} on the use table");
        }

        foreach (var table in TenantTables)
        {
            (await HasPrivilegeAsync(connection, "evidgate_operator", $"public.{table}", "SELECT"))
                .ShouldBeFalse($"the operator holds nothing on {table}");
        }

        (await ScalarAsync<long>(connection, "select count(*) from public.role_prompt_template"))
            .ShouldBe(8, "the catalogue ships the eight reviewed seeds and no placeholder row");
    }

    /// <summary>The composite tenant keys refuse a cross-project or cross-org profile, version, author and use row; the same project is the control.</summary>
    [Fact]
    public async Task CompositeKeys_RefuseCrossOrgAndCrossProjectRows()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);

        await InsertVersionAsync(connection, world.OrgA, world.ProjectA1, world.ProfileA1, 1, world.MemberA);
        var use = await InsertUseAsync(connection, world.OrgA, world.ProjectA1, world.ProfileA1, 1);
        (await CountUseAsync(connection, use)).ShouldBe(1, "the same-project version and use row are the positive control");

        var crossProjectVersion = await InsertVersionErrorAsync(
            connection, world.OrgA, world.ProjectA2, world.ProfileA1, 1, world.MemberA);
        crossProjectVersion.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossProjectVersion.ConstraintName.ShouldBe("role_profile_version_profile_fk");

        var crossOrgVersion = await InsertVersionErrorAsync(
            connection, world.OrgB, world.ProjectB1, world.ProfileA1, 1, world.MemberB);
        crossOrgVersion.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossOrgVersion.ConstraintName.ShouldBe("role_profile_version_profile_fk");

        var foreignAuthor = await InsertVersionErrorAsync(
            connection, world.OrgA, world.ProjectA1, world.ProfileA1, 2, world.MemberB);
        foreignAuthor.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        foreignAuthor.ConstraintName.ShouldBe("role_profile_version_author_fk");

        var crossOrgProfile = await Should.ThrowAsync<PostgresException>(() => ScalarAsync<Guid>(
            connection,
            "insert into public.role_profile (id, org_id, project_id) values (@id, @org_id, @project_id) returning id",
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgB), ("project_id", world.ProjectA1)));
        crossOrgProfile.ConstraintName.ShouldBe("role_profile_project_fk");

        var crossProjectUse = await InsertUseErrorAsync(
            connection, world.OrgA, world.ProjectA2, world.ProfileA1, 1);
        crossProjectUse.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossProjectUse.ConstraintName.ShouldBe("role_profile_use_version_fk");

        var crossOrgUse = await InsertUseErrorAsync(
            connection, world.OrgB, world.ProjectB1, world.ProfileA1, 1);
        crossOrgUse.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        crossOrgUse.ConstraintName.ShouldBe("role_profile_use_version_fk");
    }

    /// <summary>Catalogue provenance is capped at 500 characters and the cap is exact; 500 is the positive control.</summary>
    [Fact]
    public async Task TemplateProvenance_Over500_IsRefused()
    {
        await using var connection = await OpenOwnerAsync();
        await SeedWorldAsync(connection);
        var refused = await Should.ThrowAsync<PostgresException>(() => InsertTemplateAsync(connection, provenance: new string('p', 501)));
        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("role_prompt_template_provenance_check");
        (await InsertTemplateAsync(connection, provenance: new string('p', 500))).ShouldBe(1, "500 characters is the positive control");
    }

    /// <summary>Catalogue body is capped at 16384 characters and the cap is exact; 16384 is the positive control.</summary>
    [Fact]
    public async Task TemplateBody_Over16384_IsRefused()
    {
        await using var connection = await OpenOwnerAsync();
        await SeedWorldAsync(connection);
        var refused = await Should.ThrowAsync<PostgresException>(() => InsertTemplateAsync(connection, body: new string('b', 16385)));
        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("role_prompt_template_body_check");
        (await InsertTemplateAsync(connection, body: new string('b', 16384))).ShouldBe(1, "16384 characters is the positive control");
    }

    /// <summary>A use row's note hash must be a sha256 content address; a valid hash is the positive control.</summary>
    [Fact]
    public async Task UseRunNoteHash_NotSha256_IsRefused()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);
        await InsertVersionAsync(connection, world.OrgA, world.ProjectA1, world.ProfileA1, 1, world.MemberA);
        (await CountUseAsync(connection, await InsertUseAsync(connection, world.OrgA, world.ProjectA1, world.ProfileA1, 1))).ShouldBe(1, "a valid sha256 run_note_hash is the positive control");
        var refused = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'custom',
                    @profile_id, @run_note_hash)
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA1),
            ("ai_run_id", Guid.CreateVersion7()), ("profile_id", world.ProfileA1),
            ("content_hash", Hash('a')), ("run_note_hash", "sha256:not-a-hash")));
        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("role_profile_use_note_hash_check");
    }

    /// <summary>The seed-copy key is MATCH FULL, the use row requires exactly one backing key, and a seed-pinned use row is accepted.</summary>
    [Fact]
    public async Task SeedCopyAndSourceChecks_AreEnforced()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);

        var partialSeed = await Should.ThrowAsync<PostgresException>(() => ScalarAsync<Guid>(
            connection,
            "insert into public.role_profile (id, org_id, project_id, seed_code) values (@id, @org_id, @project_id, @seed_code) returning id",
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA1), ("seed_code", world.SeedCode)));
        partialSeed.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        partialSeed.ConstraintName.ShouldBe("role_profile_seed_fk");

        var cloned = await ScalarAsync<Guid>(
            connection,
            """
            insert into public.role_profile
                (id, org_id, project_id, seed_code, seed_version, seed_output_kind, seed_locale)
            values (@id, @org_id, @project_id, @seed_code, 1, 'checklist', 'en') returning id
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA1), ("seed_code", world.SeedCode));
        (await CountProfileAsync(connection, cloned)).ShouldBe(1, "all four seed-copy columns naming a catalogue row are accepted");

        var seedUse = await ScalarAsync<Guid>(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 seed_template_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'seed',
                    @seed_template_id, @run_note_hash) returning id
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA1),
            ("ai_run_id", Guid.CreateVersion7()), ("profile_id", world.SeedId),
            ("content_hash", world.SeedHash), ("seed_template_id", world.SeedId), ("run_note_hash", Hash('f')));
        (await CountUseAsync(connection, seedUse)).ShouldBe(1, "a direct seed pin is accepted");

        var badSource = await Should.ThrowAsync<PostgresException>(() => ScalarAsync<Guid>(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, 1, @content_hash, 'seed',
                    @profile_id, @run_note_hash) returning id
            """,
            ("id", Guid.CreateVersion7()), ("org_id", world.OrgA), ("project_id", world.ProjectA1),
            ("ai_run_id", Guid.CreateVersion7()), ("profile_id", world.ProfileA1),
            ("content_hash", Hash('a')), ("run_note_hash", Hash('f'))));
        badSource.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        badSource.ConstraintName.ShouldBe("role_profile_use_source_target_check");
    }

    /// <summary>With no org setting the tenant tables yield zero rows for the app role; with one they yield that org's rows, narrowed to the project when set.</summary>
    [Fact]
    public async Task UnsetOrgGuc_YieldsZeroRows()
    {
        await using var connection = await OpenOwnerAsync();
        var world = await SeedWorldAsync(connection);
        await InsertVersionAsync(connection, world.OrgA, world.ProjectA1, world.ProfileA1, 1, world.MemberA);
        await InsertVersionAsync(connection, world.OrgB, world.ProjectB1, world.ProfileB1, 1, world.MemberB);
        await InsertUseAsync(connection, world.OrgA, world.ProjectA1, world.ProfileA1, 1);
        await InsertUseAsync(connection, world.OrgB, world.ProjectB1, world.ProfileB1, 1);

        var unset = await ReadCountsAsync(org: null, project: null);
        (unset.Profiles, unset.Versions, unset.Uses).ShouldBe((0L, 0L, 0L), "no tenant context returns zero rows");
        unset.Templates.ShouldBe(9, "the eight shipped seeds and the arranged one stay readable without a tenant context");

        var orgA = await ReadCountsAsync(world.OrgA, project: null);
        (orgA.Profiles, orgA.Versions, orgA.Uses).ShouldBe((1L, 1L, 1L), "the org sees its own rows only");

        var narrowed = await ReadCountsAsync(world.OrgA, world.ProjectA1);
        (narrowed.Profiles, narrowed.Versions, narrowed.Uses).ShouldBe((1L, 1L, 1L), "the matching project sees its rows");

        var otherProject = await ReadCountsAsync(world.OrgA, world.ProjectA2);
        (otherProject.Profiles, otherProject.Versions, otherProject.Uses).ShouldBe(
            (0L, 0L, 0L), "a sibling project inside the org sees nothing");

        var foreignProject = await ReadCountsAsync(world.OrgA, world.ProjectB1);
        (foreignProject.Profiles, foreignProject.Versions, foreignProject.Uses).ShouldBe(
            (0L, 0L, 0L), "another org's project sees nothing");
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid OrgA, Guid OrgB, Guid ProjectA1, Guid ProjectA2, Guid ProjectB1,
        Guid MemberA, Guid MemberB, Guid SeedId, string SeedCode, string SeedHash,
        Guid ProfileA1, Guid ProfileB1);

    private sealed record ReadCounts(long Profiles, long Versions, long Uses, long Templates);

    private async Task<NpgsqlConnection> OpenOwnerAsync()
    {
        _database ??= await _fixture.CreateDatabaseAsync();
        var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(_database));
        await connection.OpenAsync(Token);
        return connection;
    }

    private static async Task<World> SeedWorldAsync(NpgsqlConnection connection)
    {
        var orgA = Guid.CreateVersion7();
        var orgB = Guid.CreateVersion7();
        var projectA1 = Guid.CreateVersion7();
        var projectA2 = Guid.CreateVersion7();
        var projectB1 = Guid.CreateVersion7();
        var memberA = Guid.CreateVersion7();
        var memberB = Guid.CreateVersion7();
        var seedId = Guid.CreateVersion7();
        var seedCode = "probe-role";
        var seedHash = Hash('b');
        var profileA1 = Guid.CreateVersion7();
        var profileB1 = Guid.CreateVersion7();

        await SeedOrgProjectAsync(connection, orgA, projectA1, projectA2);
        await SeedOrgProjectAsync(connection, orgB, projectB1);
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", memberA), ("org_id", orgA), ("email", $"a-{memberA:N}"[..12] + "@example.test"));
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", memberB), ("org_id", orgB), ("email", $"b-{memberB:N}"[..12] + "@example.test"));
        await ExecuteAsync(
            connection,
            """
            insert into public.role_prompt_template
                (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
            values (@id, @seed_code, 1, 'checklist', 'en', 'seed body', '{}'::jsonb, @content_hash, 'probe source')
            """,
            ("id", seedId), ("seed_code", seedCode), ("content_hash", seedHash));
        await ExecuteAsync(connection, "insert into public.role_profile (id, org_id, project_id) values (@id, @org_id, @project_id)",
            ("id", profileA1), ("org_id", orgA), ("project_id", projectA1));
        await ExecuteAsync(connection, "insert into public.role_profile (id, org_id, project_id) values (@id, @org_id, @project_id)",
            ("id", profileB1), ("org_id", orgB), ("project_id", projectB1));

        return new World(orgA, orgB, projectA1, projectA2, projectB1, memberA, memberB, seedId, seedCode, seedHash, profileA1, profileB1);
    }

    private static Task<int> InsertTemplateAsync(
        NpgsqlConnection connection, string? body = null, string? provenance = null) =>
        ExecuteAsync(
            connection,
            """
            insert into public.role_prompt_template
                (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
            values (@id, @seed_code, 1, 'checklist', 'en', @body, '{}'::jsonb, @content_hash, @provenance)
            """,
            ("id", Guid.CreateVersion7()), ("seed_code", "bounds-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]),
            ("body", body ?? "seed body"), ("content_hash", Hash('b')), ("provenance", provenance ?? "probe source"));

    private static async Task SeedOrgProjectAsync(NpgsqlConnection connection, Guid org, params Guid[] projects)
    {
        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        foreach (var project in projects)
        {
            await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
                ("id", project), ("org_id", org), ("name", "Project"), ("slug", Slug("prj")));
        }
    }

    private async Task<ReadCounts> ReadCountsAsync(Guid? org, Guid? project)
    {
        _database ??= await _fixture.CreateDatabaseAsync();
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await ScalarAsync<string>(connection, transaction, "select set_config('evidgate.org_id', @v, true)",
            ("v", org?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty));
        await ScalarAsync<string>(connection, transaction, "select set_config('evidgate.project_id', @v, true)",
            ("v", project?.ToString("D", CultureInfo.InvariantCulture) ?? string.Empty));

        var counts = new ReadCounts(
            await ScalarAsync<long>(connection, transaction, "select count(*) from public.role_profile"),
            await ScalarAsync<long>(connection, transaction, "select count(*) from public.role_profile_version"),
            await ScalarAsync<long>(connection, transaction, "select count(*) from public.role_profile_use"),
            await ScalarAsync<long>(connection, transaction, "select count(*) from public.role_prompt_template"));
        await transaction.RollbackAsync(Token);
        return counts;
    }

    private static async Task<Guid> InsertVersionAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid profile, int versionNo, Guid author) =>
        await ScalarAsync<Guid>(
            connection,
            """
            insert into public.role_profile_version
                (id, org_id, project_id, profile_id, version_no, content, content_hash, author_membership_id)
            values (@id, @org_id, @project_id, @profile_id, @version_no, '{}'::jsonb, @content_hash, @author)
            returning id
            """,
            ("id", Guid.CreateVersion7()), ("org_id", org), ("project_id", project), ("profile_id", profile),
            ("version_no", versionNo), ("content_hash", Hash('a')), ("author", author));

    private static async Task<PostgresException> InsertVersionErrorAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid profile, int versionNo, Guid author) =>
        await Should.ThrowAsync<PostgresException>(() =>
            InsertVersionAsync(connection, org, project, profile, versionNo, author));

    private static async Task<Guid> InsertUseAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid profile, int versionNo) =>
        await ScalarAsync<Guid>(
            connection,
            """
            insert into public.role_profile_use
                (id, org_id, project_id, ai_run_id, profile_id, version_no, content_hash, source,
                 custom_profile_id, run_note_hash)
            values (@id, @org_id, @project_id, @ai_run_id, @profile_id, @version_no, @content_hash, 'custom',
                    @profile_id, @run_note_hash)
            returning id
            """,
            ("id", Guid.CreateVersion7()), ("org_id", org), ("project_id", project),
            ("ai_run_id", Guid.CreateVersion7()), ("profile_id", profile), ("version_no", versionNo),
            ("content_hash", Hash('a')), ("run_note_hash", Hash('f')));

    private static async Task<PostgresException> InsertUseErrorAsync(
        NpgsqlConnection connection, Guid org, Guid project, Guid profile, int versionNo) =>
        await Should.ThrowAsync<PostgresException>(() =>
            InsertUseAsync(connection, org, project, profile, versionNo));

    private static async Task<long> CountUseAsync(NpgsqlConnection connection, Guid useId) =>
        await ScalarAsync<long>(connection, "select count(*) from public.role_profile_use where id = @id", ("id", useId));

    private static async Task<long> CountProfileAsync(NpgsqlConnection connection, Guid profileId) =>
        await ScalarAsync<long>(connection, "select count(*) from public.role_profile where id = @id", ("id", profileId));

    private static async Task<bool> HasPrivilegeAsync(NpgsqlConnection connection, string role, string table, string privilege) =>
        await ScalarAsync<bool>(
            connection,
            "select has_table_privilege(@role, @table, @privilege)",
            ("role", role), ("table", table), ("privilege", privilege));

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
