using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// Migration 0186's approved script revisions: the parent-matching trigger, append-only rows, the owner-only erasure
/// delete, the tenant policy and the app role's SELECT + INSERT only grants.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ScriptRevisionSchemaTests
{
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OtherHash = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public ScriptRevisionSchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The app role holds SELECT and INSERT only; UPDATE and DELETE are refused on the revision table.</summary>
    [Fact]
    public async Task AppRole_HoldsOnlySelectAndInsert_AndUpdateDeleteAreRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);
        await ExecuteAsync(owner, RevisionSql(world));

        foreach (var privilege in new[] { "SELECT", "INSERT" })
        {
            (await ScalarAsync<bool>(owner, $"select has_table_privilege('evidgate_app', 'public.script_revision', '{privilege}')"))
                .ShouldBeTrue($"the app role {privilege}s");
        }

        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
        {
            (await ScalarAsync<bool>(owner, $"select has_table_privilege('evidgate_app', 'public.script_revision', '{privilege}')"))
                .ShouldBeFalse($"the app role never holds {privilege}");
        }

        (await AppErrorAsync(world.Org, "update public.script_revision set lint_state = 'passed' where id = @id", world.Revision))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppErrorAsync(world.Org, "delete from public.script_revision where id = @id", world.Revision))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        (await AppCountAsync(world.Org, "select count(*) from public.script_revision", setOrg: false)).ShouldBe(0, "no tenant set: no rows");
        (await AppCountAsync(world.Org, "select count(*) from public.script_revision", setOrg: true)).ShouldBe(1, "the positive control");
    }

    /// <summary>An unset tenant sees nothing in the revision table while the owner sees the row; another org sees none.</summary>
    [Fact]
    public async Task TenantPolicy_UnsetOrOtherOrganization_SeesNoRows()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);
        await ExecuteAsync(owner, RevisionSql(world));

        (await ScalarAsync<long>(owner, "select count(*) from public.script_revision where id = @id", ("id", world.Revision))).ShouldBe(1);
        (await AppCountAsync(world.Org, "select count(*) from public.script_revision", setOrg: false)).ShouldBe(0);
        (await AppCountAsync(Guid.CreateVersion7(), "select count(*) from public.script_revision", setOrg: true)).ShouldBe(0);
        (await AppCountAsync(world.Org, "select count(*) from public.script_revision", setOrg: true)).ShouldBe(1);
    }

    /// <summary>A revision that differs from its script in text, hash, case, case version, catalogue case or lint is refused.</summary>
    [Fact]
    public async Task Insert_MismatchWithParentScript_IsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        foreach (var variant in new[]
                 {
                     RevisionSql(world, content: "// evidgate.script: altered"),
                     RevisionSql(world, contentHash: OtherHash),
                     RevisionSql(world, caseId: world.OtherCase),
                     RevisionSql(world, caseVersionNo: 2),
                     RevisionSql(world, testCaseId: world.CatalogCase),
                     RevisionSql(world, lintState: "passed"),
                 })
        {
            var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(owner, variant));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            error.MessageText.ShouldContain("script_revision_parent");
        }

        var unbound = await InsertScriptAsync(owner, world, unboundCount: 1);
        var unboundError = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, RevisionSql(world, scriptId: unbound)));
        unboundError.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        unboundError.MessageText.ShouldContain("script_revision_parent");

        // A script whose lint failed is stored, but a revision never carries a failed lint.
        await ExecuteAsync(owner, $"update public.generated_script set lint_state = 'failed' where id = @id", ("id", world.Script));
        var failedLint = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, RevisionSql(world, lintState: "failed")));
        failedLint.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        failedLint.ConstraintName.ShouldBe("script_revision_lint_state_check");

        await ExecuteAsync(owner, $"update public.generated_script set lint_state = 'passed' where id = @id", ("id", world.Script));
        await ExecuteAsync(owner, RevisionSql(
            world, scriptId: await InsertScriptAsync(owner, world, lintState: "passed"), lintState: "passed"));
        (await ScalarAsync<long>(owner, "select count(*) from public.script_revision where script_id = @id", ("id", world.Script)))
            .ShouldBe(0, "no mismatch stored a row");
    }

    /// <summary>A matching revision is stored once; the unique script key refuses a second row for the same script.</summary>
    [Fact]
    public async Task Insert_MatchingParent_StoresOnceAndRefusesASecondRevision()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        await ExecuteAsync(owner, RevisionSql(world));
        (await ScalarAsync<long>(owner, "select count(*) from public.script_revision where script_id = @id", ("id", world.Script))).ShouldBe(1);

        var second = RevisionSql(world, scriptId: world.Script, id: Guid.CreateVersion7());
        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(owner, second));
        error.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        error.ConstraintName.ShouldBe("script_revision_script_key");
    }

    /// <summary>
    /// <c>evidgate_id</c> is the linked catalogue case's <c>annotation_id</c>, whatever the INSERT supplies, and null
    /// for a script with no link: it is the value the script's test carries, so results match the case.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f")]
    public async Task Insert_EvidgateId_IsTheLinkedCasesAnnotationId_WhateverTheCallerSends(string? supplied)
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);
        var linked = Guid.CreateVersion7();
        await ExecuteAsync(owner, ScriptSql(world, linked, testCaseId: world.CatalogCase));
        var annotationId = await ScalarAsync<Guid>(
            owner, "select annotation_id from public.test_case where id = @id", ("id", world.CatalogCase));
        annotationId.ShouldNotBe(world.CatalogCase);

        await ExecuteAsync(owner, RevisionSql(
            world, scriptId: linked, testCaseId: world.CatalogCase, evidgateId: supplied));
        var unlinkedRevision = Guid.CreateVersion7();
        await ExecuteAsync(owner, RevisionSql(world, id: unlinkedRevision, evidgateId: supplied));

        (await ScalarAsync<string>(
                owner, "select evidgate_id from public.script_revision where script_id = @id", ("id", linked)))
            .ShouldBe(annotationId.ToString("D"));
        (await ScalarAsync<bool>(
                owner, "select evidgate_id is null from public.script_revision where id = @id", ("id", unlinkedRevision)))
            .ShouldBeTrue();
    }

    /// <summary>
    /// The case link is keyed by organization only, so a script can point at a sibling project's case; its revision
    /// must not take that case's <c>annotation_id</c>, or one project's results would name another's case.
    /// </summary>
    [Fact]
    public async Task Insert_EvidgateId_IsNull_ForACaseOfASiblingProject()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);
        var sibling = Guid.CreateVersion7();
        var siblingCase = Guid.CreateVersion7();
        var script = Guid.CreateVersion7();
        await ExecuteAsync(owner, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", sibling), ("org_id", world.Org), ("name", "Sibling"), ("slug", Slug("prj")));
        await ExecuteAsync(owner,
            "insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit) " +
            "values (@id, @org_id, @project_id, @annotation_id, 'Sibling case', 'playwright', 'abcdef0')",
            ("id", siblingCase), ("org_id", world.Org), ("project_id", sibling), ("annotation_id", Guid.CreateVersion7()));
        await ExecuteAsync(owner, ScriptSql(world, script, testCaseId: siblingCase));

        await ExecuteAsync(owner, RevisionSql(world, scriptId: script, testCaseId: siblingCase));

        (await ScalarAsync<bool>(
                owner, "select evidgate_id is null from public.script_revision where script_id = @id", ("id", script)))
            .ShouldBeTrue();
    }

    /// <summary>No role updates a revision; the owner's erasure deletes the revision before its script.</summary>
    [Fact]
    public async Task Update_IsRefused_AndOwnerDeletesRevisionBeforeScript()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);
        await ExecuteAsync(owner, RevisionSql(world));

        var update = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.script_revision set lint_state = 'passed' where id = @id", ("id", world.Revision)));
        update.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        update.MessageText.ShouldContain("script_revision is append-only");

        // The steps go first so the revision is the only thing still holding the script.
        await ExecuteAsync(owner, "delete from public.generated_script_step where id = @id", ("id", world.Step));
        var scriptFirst = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "delete from public.generated_script where id = @id", ("id", world.Script)));
        scriptFirst.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        scriptFirst.ConstraintName.ShouldBe("script_revision_script_fk");

        await ExecuteAsync(owner, "delete from public.script_revision where id = @id", ("id", world.Revision));
        await ExecuteAsync(owner, "delete from public.generated_script where id = @id", ("id", world.Script));

        (await ScalarAsync<long>(owner, "select count(*) from public.script_revision where script_id = @id", ("id", world.Script))).ShouldBe(0);
        (await ScalarAsync<long>(owner, "select count(*) from public.generated_script where id = @id", ("id", world.Script))).ShouldBe(0);
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid Member, Guid Case, Guid OtherCase, Guid CatalogCase,
        Guid Script, Guid Step, Guid Revision);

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
        var project = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var script = Guid.CreateVersion7();
        var step = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();

        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", project), ("org_id", org), ("name", "Project"), ("slug", Slug("prj")));
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", Email("m")));

        var caseId = await InsertCaseAsync(connection, org, project, "GEN-001", position: 0);
        var otherCase = await InsertCaseAsync(connection, org, project, "GEN-002", position: 1);
        var catalogCase = Guid.CreateVersion7();
        await ExecuteAsync(connection,
            "insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit) " +
            "values (@id, @org_id, @project_id, @annotation_id, 'Catalog case', 'playwright', 'abcdef0')",
            ("id", catalogCase), ("org_id", org), ("project_id", project), ("annotation_id", Guid.CreateVersion7()));

        var world = new World(org, project, member, caseId, otherCase, catalogCase, script, step, revision);
        await ExecuteAsync(connection, ScriptSql(world, script, caseId));
        await ExecuteAsync(connection,
            "insert into public.generated_script_step " +
            "(id, org_id, project_id, script_id, step_no, binding_state, binding_source, reason) " +
            "values (@id, @org_id, @project_id, @script_id, 1, 'unbound', 'none', 'no_candidate')",
            ("id", step), ("org_id", org), ("project_id", project), ("script_id", script));
        return world;
    }

    private static async Task<Guid> InsertScriptAsync(
        NpgsqlConnection connection,
        World world,
        int unboundCount = 0,
        string lintState = "unavailable")
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(
            connection,
            ScriptSql(world, id, world.Case, unboundCount: unboundCount, lintState: lintState));
        return id;
    }

    private static async Task<Guid> InsertCaseAsync(NpgsqlConnection connection, Guid org, Guid project, string code, int position)
    {
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        await ExecuteAsync(connection,
            "insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) " +
            "values (@id, @org_id, @project_id, null, 'module', 'Node', @position)",
            ("id", node), ("org_id", org), ("project_id", project), ("position", position));
        await ExecuteAsync(connection,
            "insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position) " +
            "values (@id, @org_id, @project_id, @feature_node_id, 'Item', 'high', 'active', 'manual', 0)",
            ("id", item), ("org_id", org), ("project_id", project), ("feature_node_id", node));
        await ExecuteAsync(connection,
            "insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source) " +
            "values (@id, @org_id, @project_id, @checklist_item_id, @code, 'Case', '{}'::jsonb, 'high', 'approved', 'manual')",
            ("id", manual), ("org_id", org), ("project_id", project), ("checklist_item_id", item), ("code", code));
        return manual;
    }

    private static string Lit(string? value) => value is null ? "null" : "'" + value.Replace("'", "''") + "'";

    private static string ScriptSql(
        World world,
        Guid scriptId,
        Guid? caseId = null,
        int caseVersionNo = 1,
        string content = "// evidgate.script: probe",
        string contentHash = Hash,
        string lintState = "unavailable",
        int boundCount = 1,
        int unboundCount = 0,
        Guid? testCaseId = null) =>
        $"""
        insert into public.generated_script
            (id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name,
             environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
             not_applicable_count, created_by)
        values ('{scriptId:D}', '{world.Org:D}', '{world.Project:D}', '{caseId ?? world.Case:D}', {caseVersionNo},
                {Lit(testCaseId?.ToString("D"))}, 'staging', '{Hash}', 'draft', {Lit(content)}, {Lit(contentHash)},
                {Lit(lintState)}, {boundCount}, {unboundCount}, 0, '{world.Member:D}')
        """;

    private static string RevisionSql(
        World world,
        Guid? id = null,
        Guid? scriptId = null,
        Guid? caseId = null,
        int caseVersionNo = 1,
        string content = "// evidgate.script: probe",
        string contentHash = Hash,
        string lintState = "unavailable",
        Guid? testCaseId = null,
        string? evidgateId = null) =>
        $"""
        insert into public.script_revision
            (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id,
             content, content_hash, lint_state, approved_by{(evidgateId is null ? "" : ", evidgate_id")})
        values ('{id ?? world.Revision:D}', '{world.Org:D}', '{world.Project:D}', '{scriptId ?? world.Script:D}',
                '{caseId ?? world.Case:D}', {caseVersionNo}, {Lit(testCaseId?.ToString("D"))}, {Lit(content)},
                {Lit(contentHash)}, {Lit(lintState)}, '{world.Member:D}'{(evidgateId is null ? "" : ", " + Lit(evidgateId))})
        """;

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

    private async Task<long> AppCountAsync(Guid org, string sql, bool setOrg)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database!));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        if (setOrg)
        {
            await using var set = new NpgsqlCommand("select set_config('evidgate.org_id', @v, true)", connection, transaction);
            set.Parameters.AddWithValue("v", org.ToString("D", CultureInfo.InvariantCulture));
            await set.ExecuteNonQueryAsync(Token);
        }

        await using var count = new NpgsqlCommand(sql, connection, transaction);
        var rows = (long)(await count.ExecuteScalarAsync(Token))!;
        await transaction.RollbackAsync(Token);
        return rows;
    }

    private async Task<PostgresException> AppErrorAsync(Guid org, string sql, Guid id)
    {
        await using var connection = new NpgsqlConnection(_fixture.AppConnectionString(_database!));
        await connection.OpenAsync(Token);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var set = new NpgsqlCommand("select set_config('evidgate.org_id', @v, true)", connection, transaction))
        {
            set.Parameters.AddWithValue("v", org.ToString("D", CultureInfo.InvariantCulture));
            await set.ExecuteNonQueryAsync(Token);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", id);
        return await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Token));
    }

    private static string Slug(string prefix) =>
        $"{prefix}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12]}";

    private static string Email(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";
}
