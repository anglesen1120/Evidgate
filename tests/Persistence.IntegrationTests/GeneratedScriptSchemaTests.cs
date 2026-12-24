using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// Migration 0174's registered scripts and step bindings: the tenant composite keys, the shape CHECKs of a step,
/// the immutable content and state arcs of a script, and the app role's SELECT + INSERT only grants.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class GeneratedScriptSchemaTests
{
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string TrueCheck = """{"exists":true,"unique":true,"visible":true,"enabled":true}""";

    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public GeneratedScriptSchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The app role holds SELECT and INSERT only; UPDATE, DELETE and TRUNCATE are refused on both tables.</summary>
    [Fact]
    public async Task AppRole_HoldsOnlySelectAndInsert_AndDeleteIsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        foreach (var table in new[] { "public.generated_script", "public.generated_script_step" })
        {
            foreach (var privilege in new[] { "SELECT", "INSERT" })
            {
                (await ScalarAsync<bool>(owner, $"select has_table_privilege('evidgate_app', '{table}', '{privilege}')"))
                    .ShouldBeTrue($"{table}: the app role {privilege}s");
            }

            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                (await ScalarAsync<bool>(owner, $"select has_table_privilege('evidgate_app', '{table}', '{privilege}')"))
                    .ShouldBeFalse($"{table}: the app role never holds {privilege}");
            }
        }

        (await AppErrorAsync(world.Org, "delete from public.generated_script_step where id = @id", world.Step))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppErrorAsync(world.Org, "delete from public.generated_script where id = @id", world.Script))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        // The app role moves state along the guarded edges only, and cannot rewrite what was registered or when it moved.
        (await AppErrorAsync(world.Org, "update public.generated_script set state = 'flaky' where id = @id", world.Script))
            .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        foreach (var column in new[] { "content_hash = content_hash", "activated_at = now()", "retired_at = now()" })
        {
            (await AppErrorAsync(world.Org, $"update public.generated_script set {column} where id = @id", world.Script))
                .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, column);
        }


        // The seed holds one script with one step in each of the organization's two projects.
        (await AppCountAsync(world.Org, "select count(*) from public.generated_script")).ShouldBe(2, "the positive control");
        (await AppCountAsync(world.Org, "select count(*) from public.generated_script_step")).ShouldBe(2, "the positive control");
    }

    /// <summary>A step naming a script of another project in the same org fails the composite script key.</summary>
    [Fact]
    public async Task Insert_CrossProjectStep_IsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, StepSql(world, 2, "unbound", "none", reason: "no_candidate", scriptId: world.OtherScript, projectId: world.Project)));
        error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        error.ConstraintName.ShouldBe("generated_script_step_script_fk");

        (await ScalarAsync<long>(owner, "select count(*) from public.generated_script_step where script_id = @id", ("id", world.OtherScript)))
            .ShouldBe(1, "the other script keeps only its own step");
    }

    /// <summary>A script naming a manual case of another project fails the composite case key.</summary>
    [Fact]
    public async Task Insert_CrossProjectManualCase_IsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, ScriptSql(world, world.OtherCase, Guid.CreateVersion7())));
        error.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        error.ConstraintName.ShouldBe("generated_script_manual_case_fk");
    }

    /// <summary>A bound step needs a true pre-action check and a locator; an unbound step needs its reason and none.</summary>
    [Fact]
    public async Task Insert_BoundOrUnboundShape_IsChecked()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "rules", "role", "button", "Save")))
            .ShouldBe("generated_script_step_bound_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "rules", "role", "button", "Save",
            """{"exists":true,"unique":true,"visible":true,"enabled":false}""")))
            .ShouldBe("generated_script_step_bound_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "rules", null, null, null, TrueCheck)))
            .ShouldBe("generated_script_step_bound_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "none", "role", "button", "Save", TrueCheck)))
            .ShouldBe("generated_script_step_bound_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "guess", "role", "button", "Save", TrueCheck)))
            .ShouldBe("generated_script_step_binding_source_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "unbound", "none", "role", "button", "Save", TrueCheck, "no_candidate")))
            .ShouldBe("generated_script_step_bound_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "unbound", "none")))
            .ShouldBe("generated_script_step_reason_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "unbound", "none", reason: "navigation_only")))
            .ShouldBe("generated_script_step_reason_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "rules", "role", "button", null, TrueCheck)))
            .ShouldBe("generated_script_step_locator_shape_check");
        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "rules", "testid", "Save", "Save", TrueCheck)))
            .ShouldBe("generated_script_step_locator_shape_check");

        // Positive controls: the rules source, a model source and an unbound closed reason all pass.
        await ExecuteAsync(owner, StepSql(world, 2, "bound", "model", "role", "button", "Save", TrueCheck));
        await ExecuteAsync(owner, StepSql(world, 3, "unbound", "none", reason: "no_candidate"));
        await ExecuteAsync(owner, StepSql(world, 4, "not_applicable", "none", reason: "navigation_only"));
    }

    /// <summary>The content address is a sha256 grammar, the content caps at 262144 octets and a locator at 200 code points.</summary>
    [Fact]
    public async Task Insert_Boundaries_AreChecked()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        (await StepCheckAsync(owner, world, StepSql(world, 2, "bound", "rules", "testid", new string('x', 201), null, TrueCheck)))
            .ShouldBe("generated_script_step_locator_value_check");
        await ExecuteAsync(owner, StepSql(world, 2, "bound", "rules", "testid", new string('x', 200), null, TrueCheck));
        (await StepCheckAsync(owner, world, StepSql(world, 3, "bound", "rules", "role", "button", new string('n', 201), TrueCheck)))
            .ShouldBe("generated_script_step_locator_name_check");

        (await ScriptCheckAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), content: new string('a', 262145))))
            .ShouldBe("generated_script_content_check");
        (await ScriptCheckAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), content: new string('\u00e9', 131073))))
            .ShouldBe("generated_script_content_check");
        await ExecuteAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), content: new string('a', 262144)));
        await ExecuteAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), content: new string('\u00e9', 131072)));

        (await ScriptCheckAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), contentHash: "sha256:abc")))
            .ShouldBe("generated_script_content_hash_check");
        (await ScriptCheckAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), environmentUrlHash: "sha256:abc")))
            .ShouldBe("generated_script_environment_url_hash_check");
        (await ScriptCheckAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), environmentName: "Staging")))
            .ShouldBe("generated_script_environment_name_check");
        (await ScriptCheckAsync(owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), lintState: "skipped")))
            .ShouldBe("generated_script_lint_state_check");
    }

    /// <summary>The text, content address, case version and environment are fixed at insert; the state and lint move.</summary>
    [Fact]
    public async Task Update_ContentOrIdentity_IsRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        foreach (var assignment in new[]
                 {
                     "content = content || ' '",
                     "content_hash = 'sha256:" + new string('b', 64) + "'",
                     "manual_case_version_no = manual_case_version_no + 1",
                     "environment_name = 'production'",
                     "environment_url_hash = 'sha256:" + new string('c', 64) + "'",
                     "created_by = '" + Guid.CreateVersion7().ToString("D", CultureInfo.InvariantCulture) + "'",
                 })
        {
            var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
                owner, $"update public.generated_script set {assignment} where id = @id", ("id", world.Script)));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
            error.MessageText.ShouldContain("generated_script_immutable");
        }

        var before = await ScalarAsync<int>(owner, "select version from public.generated_script where id = @id", ("id", world.Script));
        await ExecuteAsync(owner, "update public.generated_script set lint_state = 'passed' where id = @id", ("id", world.Script));
        (await ScalarAsync<int>(owner, "select version from public.generated_script where id = @id", ("id", world.Script)))
            .ShouldBe(before + 1, "the version trigger still runs on an allowed update");
    }

    /// <summary>A script is born draft and only walks draft to active to flaky to retired; a step is append-only.</summary>
    [Fact]
    public async Task StateArc_AndStepImmutability_AreEnforced()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        var insertActive = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, ScriptSql(world, world.Case, Guid.CreateVersion7(), state: "active")));
        insertActive.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        insertActive.MessageText.ShouldContain("generated_script_state");

        var draftToRetired = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.generated_script set state = 'retired' where id = @id", ("id", world.Script)));
        draftToRetired.MessageText.ShouldContain("generated_script_state");

        var activeScript = await InsertDraftAsync(owner, world);
        await ExecuteAsync(owner, "update public.generated_script set state = 'active' where id = @id", ("id", activeScript));
        var backToDraft = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.generated_script set state = 'draft' where id = @id", ("id", activeScript)));
        backToDraft.MessageText.ShouldContain("generated_script_state");

        await ExecuteAsync(owner, "update public.generated_script set state = 'flaky' where id = @id", ("id", activeScript));
        await ExecuteAsync(owner, "update public.generated_script set state = 'active' where id = @id", ("id", activeScript));

        // Retirement is reached from flaky only.
        var activeToRetired = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.generated_script set state = 'retired' where id = @id", ("id", activeScript)));
        activeToRetired.MessageText.ShouldContain("generated_script_state");

        await ExecuteAsync(owner, "update public.generated_script set state = 'flaky' where id = @id", ("id", activeScript));
        await ExecuteAsync(owner, "update public.generated_script set state = 'retired' where id = @id", ("id", activeScript));
        var afterRetired = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.generated_script set state = 'active' where id = @id", ("id", activeScript)));
        afterRetired.MessageText.ShouldContain("generated_script_state");

        var stepUpdate = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "update public.generated_script_step set reason = 'element_not_reached' where id = @id", ("id", world.Step)));
        stepUpdate.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        stepUpdate.MessageText.ShouldContain("generated_script_step is append-only");
    }

    /// <summary>The owner erasure path deletes a step before its script; a script with steps cannot go first.</summary>
    [Fact]
    public async Task Delete_OwnerMustRemoveStepsFirst()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        var scriptFirst = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            owner, "delete from public.generated_script where id = @id", ("id", world.Script)));
        scriptFirst.SqlState.ShouldBe(PostgresErrorCodes.ForeignKeyViolation);
        scriptFirst.ConstraintName.ShouldBe("generated_script_step_script_fk");

        await ExecuteAsync(owner, "delete from public.generated_script_step where id = @id", ("id", world.Step));
        await ExecuteAsync(owner, "delete from public.generated_script where id = @id", ("id", world.Script));
        (await ScalarAsync<long>(owner, "select count(*) from public.generated_script where id = @id", ("id", world.Script))).ShouldBe(0);
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid OtherProject, Guid Member,
        Guid Case, Guid OtherCase, Guid Script, Guid OtherScript, Guid Step);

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
        var otherProject = Guid.CreateVersion7();
        var member = Guid.CreateVersion7();
        var script = Guid.CreateVersion7();
        var otherScript = Guid.CreateVersion7();
        var step = Guid.CreateVersion7();

        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        foreach (var (id, name) in new[] { (project, "Project"), (otherProject, "Other") })
        {
            await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
                ("id", id), ("org_id", org), ("name", name), ("slug", Slug("prj")));
        }

        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", Email("m")));

        var caseId = await InsertCaseAsync(connection, org, project, "GEN-001");
        var otherCaseId = await InsertCaseAsync(connection, org, otherProject, "GEN-002");
        var world = new World(org, project, otherProject, member, caseId, otherCaseId, script, otherScript, step);

        await ExecuteAsync(connection, ScriptSql(world, caseId, script));
        await ExecuteAsync(connection, ScriptSql(world, otherCaseId, otherScript, otherProject));
        await ExecuteAsync(connection,
            StepSql(world, 1, "bound", "rules", "role", "button", "Save", TrueCheck, scriptId: script, stepId: step));
        await ExecuteAsync(connection,
            StepSql(world, 1, "bound", "rules", "role", "button", "Save", TrueCheck, scriptId: otherScript, projectId: otherProject));
        return world;
    }

    private static async Task<Guid> InsertCaseAsync(NpgsqlConnection connection, Guid org, Guid project, string code)
    {
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        await ExecuteAsync(connection,
            """
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values (@id, @org_id, @project_id, null, 'module', 'Node', 0)
            """,
            ("id", node), ("org_id", org), ("project_id", project));
        await ExecuteAsync(connection,
            """
            insert into public.checklist_item
                (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values (@id, @org_id, @project_id, @feature_node_id, 'Item', 'high', 'active', 'manual', 0)
            """,
            ("id", item), ("org_id", org), ("project_id", project), ("feature_node_id", node));
        await ExecuteAsync(connection,
            """
            insert into public.manual_test_case
                (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values (@id, @org_id, @project_id, @checklist_item_id, @code, 'Case', '{}'::jsonb, 'high', 'approved', 'manual')
            """,
            ("id", manual), ("org_id", org), ("project_id", project), ("checklist_item_id", item), ("code", code));
        return manual;
    }

    private static string Lit(string? value) => value is null ? "null" : "'" + value.Replace("'", "''") + "'";

    private static string ScriptSql(
        World world,
        Guid caseId,
        Guid scriptId,
        Guid? projectId = null,
        string content = "// evidgate.script: probe",
        string contentHash = Hash,
        string environmentUrlHash = Hash,
        string environmentName = "staging",
        string lintState = "unavailable",
        string state = "draft") =>
        $"""
        insert into public.generated_script
            (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name,
             environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
             not_applicable_count, created_by)
        values ('{scriptId:D}', '{world.Org:D}', '{projectId ?? world.Project:D}', '{caseId:D}', 1, {Lit(environmentName)},
                {Lit(environmentUrlHash)}, {Lit(state)}, {Lit(content)}, {Lit(contentHash)}, {Lit(lintState)}, 1, 0, 0,
                '{world.Member:D}')
        """;

    private static string StepSql(
        World world,
        int stepNo,
        string state,
        string source,
        string? strategy = null,
        string? value = null,
        string? name = null,
        string? check = null,
        string? reason = null,
        Guid? scriptId = null,
        Guid? projectId = null,
        Guid? stepId = null) =>
        $"""
        insert into public.generated_script_step
            (id, org_id, project_id, script_id, step_no, binding_state, binding_source, reason, locator_strategy,
             locator_value, locator_name, pre_action_check)
        values ('{stepId ?? Guid.CreateVersion7():D}', '{world.Org:D}', '{projectId ?? world.Project:D}', '{scriptId ?? world.Script:D}',
                {stepNo}, {Lit(state)}, {Lit(source)}, {Lit(reason)}, {Lit(strategy)}, {Lit(value)}, {Lit(name)},
                {Lit(check)}::jsonb)
        """;

    private static async Task<Guid> InsertDraftAsync(NpgsqlConnection connection, World world)
    {
        var id = Guid.CreateVersion7();
        await ExecuteAsync(connection, ScriptSql(world, world.Case, id));
        return id;
    }

    private static Task<string?> StepCheckAsync(NpgsqlConnection connection, World world, string sql) =>
        CheckErrorAsync(connection, sql);

    private static Task<string?> ScriptCheckAsync(NpgsqlConnection connection, string sql) =>
        CheckErrorAsync(connection, sql);

    private static async Task<string?> CheckErrorAsync(NpgsqlConnection connection, string sql)
    {
        var error = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(connection, sql));
        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        return error.ConstraintName;
    }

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
}
