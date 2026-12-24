using System.Globalization;
using Npgsql;
using Shouldly;
using Xunit;

namespace Persistence.IntegrationTests;

/// <summary>
/// Migration 0191's script run tables and 0190's <c>run.origin</c>: the app role reads and inserts pins and evidence
/// only, never updates or deletes them, never changes a run's origin, and only the sweep role may execute the
/// cross-tenant due definer.
/// </summary>
[Collection(PersistenceSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ScriptRunSchemaTests
{
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private readonly PostgresPersistenceFixture _fixture;
    private string? _database;

    public ScriptRunSchemaTests(PostgresPersistenceFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Pins and evidence rows are append-only for the app role: no UPDATE grant and no DELETE grant.</summary>
    [Fact]
    public async Task AppRole_HoldsOnlySelectAndInsert_OnPinAndEvidence_AndUpdateDeleteAreRefused()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        foreach (var table in new[] { "public.script_run_pin", "public.generated_script_run" })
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

        (await AppErrorAsync(world.Org, "update public.script_run_pin set content_hash = content_hash where id = @id", world.Pin))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppErrorAsync(world.Org, "delete from public.script_run_pin where id = @id", world.Pin))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppErrorAsync(world.Org, "update public.generated_script_run set outcome = 'red' where id = @id", world.Evidence))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        (await AppErrorAsync(world.Org, "delete from public.generated_script_run where id = @id", world.Evidence))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);

        (await AppCountAsync(world.Org, "select count(*) from public.script_run_pin", setOrg: true)).ShouldBe(2);
        (await AppCountAsync(world.Org, "select count(*) from public.script_run_pin", setOrg: false)).ShouldBe(0, "no tenant set: no rows");
        (await AppCountAsync(world.Org, "select count(*) from public.generated_script_run", setOrg: true)).ShouldBe(1);
    }

    /// <summary>The pending list is the sweep's work list: the app role deletes a row and updates its checked_at only.</summary>
    [Fact]
    public async Task Pending_AppRole_MayMoveCheckedAtAndDelete_ButNotRewriteThePinColumns()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        await AppExecuteAsync(world.Org, "update public.script_run_pending set checked_at = now() where id = @id", world.Pending);
        await AppExecuteAsync(world.Org, "delete from public.script_run_pending where id = @id", world.Pending);

        (await AppErrorAsync(world.Org, "update public.script_run_pending set script_id = script_id where id = @id", world.OtherPending))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    /// <summary>A run's origin never changes: the app role may not write the column and the trigger refuses the owner too.</summary>
    [Fact]
    public async Task RunOrigin_CannotBeChanged_ByAppRoleOrOwner()
    {
        await using var owner = await OpenOwnerAsync();
        var world = await SeedAsync(owner);

        (await AppErrorAsync(world.Org, "update public.run set origin = 'ci' where id = @id", world.Run))
            .SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        var update = await Should.ThrowAsync<PostgresException>(() =>
            ExecuteAsync(owner, "update public.run set origin = 'ci' where id = @id", ("id", world.Run)));
        update.MessageText.ShouldContain("run_identity_immutable");
        (await ScalarAsync<string>(owner, "select origin from public.run where id = @id", ("id", world.Run))).ShouldBe("unknown");
        await AppExecuteAsync(world.Org, "update public.run set updated_at = now() where id = @id", world.Run);
    }

    /// <summary>The cross-tenant due definer is executable by the scheduled sweep role alone.</summary>
    [Fact]
    public async Task ScriptStabilityDue_IsExecutableByTheSweepRoleOnly()
    {
        await using var owner = await OpenOwnerAsync();
        _ = await SeedAsync(owner);

        const string Signature = "evidgate.script_stability_due(timestamp with time zone, integer)";
        (await ScalarAsync<bool>(owner, $"select has_function_privilege('evidgate_worker_sched', '{Signature}', 'EXECUTE')"))
            .ShouldBeTrue("the scheduled sweep runs the due probe");
        foreach (var role in new[] { "evidgate_app", "evidgate_operator", "evidgate_worker", "public" })
        {
            (await ScalarAsync<bool>(owner, $"select has_function_privilege('{role}', '{Signature}', 'EXECUTE')"))
                .ShouldBeFalse($"{role} never executes the cross-tenant due probe");
        }
    }

    // ------------------------------------------------------------------ world

    private sealed record World(
        Guid Org, Guid Project, Guid Run, Guid Script, Guid Revision, Guid EvidenceRevision,
        Guid Pin, Guid Pending, Guid Evidence, Guid OtherPin, Guid OtherPending);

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
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();
        var manifest = Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        var run2 = Guid.CreateVersion7();
        var evidenceRevision = Guid.CreateVersion7();
        var evidenceRevision2 = Guid.CreateVersion7();
        var script = Guid.CreateVersion7();
        var script2 = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();
        var pin = Guid.CreateVersion7();
        var pending = Guid.CreateVersion7();
        var evidence = Guid.CreateVersion7();
        var otherPin = Guid.CreateVersion7();
        var otherPending = Guid.CreateVersion7();

        await ExecuteAsync(connection, "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
            ("id", org), ("name", "Org"), ("slug", Slug("org")));
        await ExecuteAsync(connection, "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
            ("id", project), ("org_id", org), ("name", "Project"), ("slug", Slug("prj")));
        await ExecuteAsync(connection, "insert into public.membership (id, org_id, invited_email) values (@id, @org_id, @email)",
            ("id", member), ("org_id", org), ("email", Email("m")));
        await ExecuteAsync(connection, "insert into public.suite (id, org_id, project_id, name, slug) values (@id, @org_id, @project_id, 'Smoke', @slug)",
            ("id", suite), ("org_id", org), ("project_id", project), ("slug", Slug("suite")));
        await ExecuteAsync(connection,
            "insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy) " +
            "values (@id, @org_id, @suite_id, 1, @hash, '{}'::jsonb, '{}'::jsonb)",
            ("id", suiteRevision), ("org_id", org), ("suite_id", suite), ("hash", Hash));
        await ExecuteAsync(connection,
            "insert into public.environment (id, org_id, project_id, environment_key, name) values (@id, @org_id, @project_id, 'staging', 'Staging')",
            ("id", environment), ("org_id", org), ("project_id", project));
        await ExecuteAsync(connection,
            "insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by) " +
            "values (@id, @org_id, @project_id, @environment_id, 1, '{}'::jsonb, '{}'::jsonb, @hash, 'test')",
            ("id", environmentRevision), ("org_id", org), ("project_id", project), ("environment_id", environment), ("hash", Hash));
        await ExecuteAsync(connection,
            "insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id, " +
            "shard_plan, matrix, env_needs, planned_count, document, verified_by) " +
            "values (@id, @org_id, @project_id, @hash, 1, @suite_revision_id, @environment_revision_id, '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, 0, '{}'::jsonb, 'test')",
            ("id", manifest), ("org_id", org), ("project_id", project), ("hash", Hash),
            ("suite_revision_id", suiteRevision), ("environment_revision_id", environmentRevision));
        foreach (var runId in new[] { run, run2 })
        {
            await ExecuteAsync(connection,
                "insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, collection_deadline_at, late_window_minutes) " +
                "values (@id, @org_id, @project_id, @manifest_id, @suite_revision_id, @environment_revision_id, now() + interval '1 hour', 60)",
                ("id", runId), ("org_id", org), ("project_id", project), ("manifest_id", manifest),
                ("suite_revision_id", suiteRevision), ("environment_revision_id", environmentRevision));
        }

        await ExecuteAsync(connection,
            "insert into public.evidence_revision (id, org_id, run_id, revision_no, completeness, event_watermark, manifest_hash) " +
            "values (@id, @org_id, @run_id, 1, 'incomplete', 0, @hash)",
            ("id", evidenceRevision), ("org_id", org), ("run_id", run), ("hash", Hash));
        await ExecuteAsync(connection,
            "insert into public.evidence_revision (id, org_id, run_id, revision_no, completeness, event_watermark, manifest_hash) " +
            "values (@id, @org_id, @run_id, 1, 'incomplete', 0, @hash)",
            ("id", evidenceRevision2), ("org_id", org), ("run_id", run2), ("hash", Hash));

        var caseRow = await InsertManualCaseAsync(connection, org, project);
        foreach (var scriptId in new[] { script, script2 })
        {
            await ExecuteAsync(connection,
                "insert into public.generated_script (id, org_id, project_id, manual_test_case_id, manual_case_version_no, environment_name, " +
                "environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count, not_applicable_count, created_by) " +
                "values (@id, @org_id, @project_id, @case_id, 1, 'staging', @hash, 'draft', '// probe', @hash, 'unavailable', 1, 0, 0, @member)",
                ("id", scriptId), ("org_id", org), ("project_id", project), ("case_id", caseRow), ("hash", Hash), ("member", member));
        }

        await ExecuteAsync(connection,
            "insert into public.script_revision (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, " +
            "content, content_hash, lint_state, approved_by) " +
            "values (@id, @org_id, @project_id, @script_id, @case_id, 1, '// probe', @hash, 'unavailable', @member)",
            ("id", revision), ("org_id", org), ("project_id", project), ("script_id", script), ("case_id", caseRow),
            ("hash", Hash), ("member", member));
        await ExecuteAsync(connection,
            "insert into public.script_revision (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, " +
            "content, content_hash, lint_state, approved_by) " +
            "values (@id, @org_id, @project_id, @script_id, @case_id, 1, '// probe', @hash, 'unavailable', @member)",
            ("id", Guid.CreateVersion7()), ("org_id", org), ("project_id", project), ("script_id", script2), ("case_id", caseRow),
            ("hash", Hash), ("member", member));

        await ExecuteAsync(connection,
            "insert into public.script_run_pin (id, org_id, project_id, run_id, script_id, content_hash) " +
            "values (@id, @org_id, @project_id, @run_id, @script_id, @hash)",
            ("id", pin), ("org_id", org), ("project_id", project), ("run_id", run), ("script_id", script), ("hash", Hash));
        await ExecuteAsync(connection,
            "insert into public.script_run_pending (id, org_id, project_id, run_id, script_id) " +
            "values (@id, @org_id, @project_id, @run_id, @script_id)",
            ("id", pending), ("org_id", org), ("project_id", project), ("run_id", run), ("script_id", script));
        await ExecuteAsync(connection,
            "insert into public.script_run_pin (id, org_id, project_id, run_id, script_id, content_hash) " +
            "values (@id, @org_id, @project_id, @run_id, @script_id, @hash)",
            ("id", otherPin), ("org_id", org), ("project_id", project), ("run_id", run2), ("script_id", script), ("hash", Hash));
        await ExecuteAsync(connection,
            "insert into public.script_run_pending (id, org_id, project_id, run_id, script_id) " +
            "values (@id, @org_id, @project_id, @run_id, @script_id)",
            ("id", otherPending), ("org_id", org), ("project_id", project), ("run_id", run2), ("script_id", script));
        await ExecuteAsync(connection,
            "insert into public.generated_script_run (id, org_id, project_id, script_id, run_id, evidence_revision_id, revision_no, " +
            "outcome, reason, run_origin, finished_at) " +
            "values (@id, @org_id, @project_id, @script_id, @run_id, @evidence_revision_id, 1, 'excluded', 'origin_not_ci', 'unknown', now())",
            ("id", evidence), ("org_id", org), ("project_id", project), ("script_id", script), ("run_id", run),
            ("evidence_revision_id", evidenceRevision));

        return new World(org, project, run, script, revision, evidenceRevision, pin, pending, evidence, otherPin, otherPending);
    }

    private static async Task<Guid> InsertManualCaseAsync(NpgsqlConnection connection, Guid org, Guid project)
    {
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manual = Guid.CreateVersion7();
        await ExecuteAsync(connection,
            "insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) " +
            "values (@id, @org_id, @project_id, null, 'module', 'Node', 0)",
            ("id", node), ("org_id", org), ("project_id", project));
        await ExecuteAsync(connection,
            "insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position) " +
            "values (@id, @org_id, @project_id, @feature_node_id, 'Item', 'high', 'active', 'manual', 0)",
            ("id", item), ("org_id", org), ("project_id", project), ("feature_node_id", node));
        await ExecuteAsync(connection,
            "insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source) " +
            "values (@id, @org_id, @project_id, @checklist_item_id, @code, 'Case', '{}'::jsonb, 'high', 'approved', 'manual')",
            ("id", manual), ("org_id", org), ("project_id", project), ("checklist_item_id", item), ("code", "GEN-001"));
        return manual;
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

    private async Task AppExecuteAsync(Guid org, string sql, Guid id)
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
        (await command.ExecuteNonQueryAsync(Token)).ShouldBe(1);
        await transaction.CommitAsync(Token);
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
