using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// What the database refuses of a file owned by a generated script, as the application role; every refusal is paired
/// with the same row without the fault.
/// </summary>
[Trait("Category", "Docker")]
public sealed class GeneratedScriptFileConstraintTests(PostgresTenancyFixture fixture)
{
    private const string OwnerCheck = "artifact_script_owner_check";

    private const string ScopeCheck = "artifact_run_scope_check";

    private const string KeyCheck = "artifact_object_key_shape_check";

    private static readonly string Digest = "sha256:" + new string('b', 64);

    private static readonly string ExecutionKey = new('a', 64);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, string> Faults => new()
    {
        { "manual_case_owner", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "run_owner", PostgresErrorCodes.CheckViolation, ScopeCheck },
        { "no_owner", PostgresErrorCodes.CheckViolation, ScopeCheck },
        { "steps_without_script", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "script_without_steps", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "wrong_kind", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "not_sensitive", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "no_step", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "step_zero", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "step_past_200", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "null_step", PostgresErrorCodes.CheckViolation, OwnerCheck },
        { "input_key", PostgresErrorCodes.CheckViolation, KeyCheck },
        { "other_scripts_key", PostgresErrorCodes.CheckViolation, KeyCheck },
        { "script_of_another_project", PostgresErrorCodes.ForeignKeyViolation, "artifact_generated_script_fk" },
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public async Task Insert_FaultyScriptFile_IsRefused(string fault, string sqlState, string constraint)
    {
        var seed = await SeedAsync();
        (await InsertAsync(seed, ScriptRow(seed, seed.Script))).ShouldBe(1);
        var row = ScriptRow(seed, seed.Script);
        Break(seed, row, fault);

        var refused = await Should.ThrowAsync<PostgresException>(() => InsertAsync(seed, row));

        refused.SqlState.ShouldBe(sqlState);
        refused.ConstraintName.ShouldBe(constraint);
        (await CountAsync(seed, $"id = {row["id"]}")).ShouldBe(0);
    }

    [Fact]
    public async Task Insert_TwentyFirstLiveFile_IsRefusedUntilOneFileLeavesTheLiveStates()
    {
        var seed = await SeedAsync();
        var first = ScriptRow(seed, seed.Script);
        (await InsertAsync(seed, first)).ShouldBe(1);
        for (var file = 2; file <= 20; file++)
        {
            (await InsertAsync(seed, ScriptRow(seed, seed.Script))).ShouldBe(1);
        }

        var refused = await Should.ThrowAsync<PostgresException>(
            () => InsertAsync(seed, ScriptRow(seed, seed.Script)));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("artifact_script_file_limit");
        (await CountAsync(seed, $"generated_script_id = '{seed.Script:D}'")).ShouldBe(20);
        (await InsertAsync(seed, ScriptRow(seed, seed.OtherScript))).ShouldBe(1);

        var dead = ScriptRow(seed, seed.Script);
        dead["state"] = "'rejected'";
        (await InsertAsync(seed, dead)).ShouldBe(1);
        (await AsApplicationAsync(seed, $"update public.artifact set state = 'rejected' where id = {first["id"]}"))
            .ShouldBe(1);
        (await InsertAsync(seed, ScriptRow(seed, seed.Script))).ShouldBe(1);
    }

    [Fact]
    public async Task Insert_FileOfARetiredScript_IsRefused()
    {
        var seed = await SeedAsync();
        (await InsertAsync(seed, ScriptRow(seed, seed.Script))).ShouldBe(1);
        await fixture.ExecuteAsync(
            seed.Database,
            $"""
            update public.generated_script set state = 'active' where id = '{seed.Script:D}';
            update public.generated_script set state = 'flaky' where id = '{seed.Script:D}';
            update public.generated_script set state = 'retired' where id = '{seed.Script:D}';
            """);

        var refused = await Should.ThrowAsync<PostgresException>(
            () => InsertAsync(seed, ScriptRow(seed, seed.Script)));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.ConstraintName.ShouldBe("artifact_script_retired");
        (await CountAsync(seed, $"generated_script_id = '{seed.Script:D}'")).ShouldBe(1);
        (await InsertAsync(seed, ScriptRow(seed, seed.OtherScript))).ShouldBe(1);
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("pending_delete")]
    [InlineData("deleted")]
    public async Task Update_OwnerColumnsOfAStoredScriptFile_AreRefused(string state)
    {
        var seed = await SeedAsync();
        var row = ScriptRow(seed, seed.Script);
        row["state"] = $"'{state}'";
        (await InsertAsync(seed, row)).ShouldBe(1);
        var where = $"where id = {row["id"]}";
        (await AsOwnerAsync(seed, $"update public.artifact set generated_script_id = generated_script_id {where}"))
            .ShouldBe(1);

        foreach (var change in new[] { $"generated_script_id = '{seed.OtherScript:D}'", "script_step_nos = '{2}'" })
        {
            var sql = $"update public.artifact set {change} {where}";
            var owner = await Should.ThrowAsync<PostgresException>(() => AsOwnerAsync(seed, sql));
            owner.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, change);
            owner.MessageText.ShouldBe("artifact_evidence_immutable", change);
            var application = await Should.ThrowAsync<PostgresException>(() => AsApplicationAsync(seed, sql));
            application.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege, change);
        }

        var lowered = await Should.ThrowAsync<PostgresException>(
            () => AsApplicationAsync(seed, $"update public.artifact set sensitivity = 'normal' {where}"));
        lowered.MessageText.ShouldBe("artifact_sensitivity_invalid: sensitive cannot become normal");
        (await AsApplicationAsync(seed, $"update public.artifact set expires_at = now() {where}")).ShouldBe(1);
    }

    [Theory]
    [InlineData("run")]
    [InlineData("requirement_input")]
    [InlineData("manual_result")]
    public async Task Update_RowWithoutAScript_StillWalksItsLifecycle(string shape)
    {
        var seed = await SeedAsync();
        var row = ScriptRow(seed, seed.Script);
        await UnownAsync(seed, row, shape);
        (await InsertAsync(seed, row)).ShouldBe(1);

        foreach (var state in new[] { "ready", "pending_delete", "deleted" })
        {
            (await AsApplicationAsync(seed, $"update public.artifact set state = '{state}' where id = {row["id"]}"))
                .ShouldBe(1, state);
        }
    }

    private static void Break(Seed seed, Dictionary<string, string> row, string fault)
    {
        var (id, org, project) = (Guid.Parse(row["id"].Trim('\'')), seed.World.Org, seed.World.Project);
        switch (fault)
        {
            case "manual_case_owner":
                row["kind"] = "'screenshot'";
                row["manual_run_id"] = $"'{seed.World.RunId:D}'";
                row["manual_run_case_id"] = $"'{seed.World.RunCaseId:D}'";
                break;
            case "run_owner":
                row["run_id"] = $"'{Guid.CreateVersion7():D}'";
                row["execution_key"] = $"'{ExecutionKey}'";
                row["attempt_no"] = "1";
                break;
            case "no_owner":
                row["generated_script_id"] = "null";
                row["script_step_nos"] = "null";
                row["object_key"] = $"'{ManualEvidenceUploadWorld.InputKey(org, project, id)}'";
                break;
            case "steps_without_script":
                row["generated_script_id"] = "null";
                row["kind"] = "'requirement_document'";
                row["object_key"] = $"'{ManualEvidenceUploadWorld.InputKey(org, project, id)}'";
                break;
            case "script_without_steps":
                row["script_step_nos"] = "null";
                break;
            case "wrong_kind":
                row["kind"] = "'trace'";
                break;
            case "not_sensitive":
                row["sensitivity"] = "'normal'";
                break;
            case "no_step":
                row["script_step_nos"] = "'{}'::smallint[]";
                break;
            case "step_zero":
                row["script_step_nos"] = "'{0}'::smallint[]";
                break;
            case "step_past_200":
                row["script_step_nos"] = "'{201}'::smallint[]";
                break;
            case "null_step":
                row["script_step_nos"] = "'{1,null}'::smallint[]";
                break;
            case "input_key":
                row["object_key"] = $"'{ManualEvidenceUploadWorld.InputKey(org, project, id)}'";
                break;
            case "other_scripts_key":
                row["object_key"] = $"'{ScriptFileSeed.Key(org, project, seed.OtherScript, id)}'";
                break;
            case "script_of_another_project":
                row["project_id"] = $"'{seed.World.SiblingProject:D}'";
                row["object_key"] = $"'{ScriptFileSeed.Key(org, seed.World.SiblingProject, seed.Script, id)}'";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fault), fault, "unknown fault");
        }
    }

    /// <summary>Turns a script file's row into one of the shapes that existed before scripts owned files.</summary>
    private async Task UnownAsync(Seed seed, Dictionary<string, string> row, string shape)
    {
        var id = Guid.Parse(row["id"].Trim('\''));
        var input = $"'{ManualEvidenceUploadWorld.InputKey(seed.World.Org, seed.World.Project, id)}'";
        row.Remove("generated_script_id");
        row.Remove("script_step_nos");
        row["sensitivity"] = "'normal'";
        row["object_key"] = input;
        switch (shape)
        {
            case "run":
                var run = await RunRowSeeder.SeedRunAsync(
                    fixture, seed.Database, seed.World.Org, projectId: seed.World.Project);
                row["kind"] = "'trace'";
                row["run_id"] = $"'{run:D}'";
                row["execution_key"] = $"'{ExecutionKey}'";
                row["attempt_no"] = "1";
                row["object_key"] = $"'pending/{seed.World.Org:D}/{id:D}'";
                break;
            case "requirement_input":
                row["kind"] = "'requirement_document'";
                break;
            case "manual_result":
                row["kind"] = "'screenshot'";
                row["manual_run_id"] = $"'{seed.World.RunId:D}'";
                row["manual_run_case_id"] = $"'{seed.World.RunCaseId:D}'";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, "unknown shape");
        }
    }

    private static Dictionary<string, string> ScriptRow(Seed seed, Guid script)
    {
        var id = Guid.CreateVersion7();
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = $"'{id:D}'",
            ["org_id"] = $"'{seed.World.Org:D}'",
            ["project_id"] = $"'{seed.World.Project:D}'",
            ["generated_script_id"] = $"'{script:D}'",
            ["script_step_nos"] = "'{1,2}'::smallint[]",
            ["kind"] = "'a11y_snapshot'",
            ["object_key"] = $"'{ScriptFileSeed.Key(seed.World.Org, seed.World.Project, script, id)}'",
            ["media_type"] = $"'{ScriptFileSeed.JsonType}'",
            ["bytes"] = "12",
            ["checksum"] = $"'{Digest}'",
            ["sensitivity"] = "'sensitive'",
            ["scan_state"] = "'pending'",
            ["state"] = "'pending_upload'",
        };
    }

    private async Task<Seed> SeedAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var world = ManualEvidenceSeed.Create();
        var seed = new Seed(database, world, Guid.CreateVersion7(), Guid.CreateVersion7());
        await fixture.ExecuteAsync(database, world.Sql(Unique.Slug("script-file")));
        await fixture.ExecuteAsync(database, ScriptFileSeed.ScriptSql(world.Org, world.Project, seed.Script));
        await fixture.ExecuteAsync(database, ScriptFileSeed.ScriptSql(world.Org, world.Project, seed.OtherScript));
        return seed;
    }

    private Task<long> CountAsync(Seed seed, string where) =>
        fixture.ScalarAsync<long>(seed.Database, $"select count(*) from public.artifact where {where}");

    private Task<int> InsertAsync(Seed seed, Dictionary<string, string> row) =>
        AsApplicationAsync(
            seed,
            $"insert into public.artifact ({string.Join(", ", row.Keys)}) values ({string.Join(", ", row.Values)})");

    private async Task<int> AsApplicationAsync(Seed seed, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(
            fixture.AppConnectionString(seed.Database), seed.World.Org);
        var rows = await scope.ExecuteAsync(sql);
        await scope.CommitAsync();
        return rows;
    }

    private async Task<int> AsOwnerAsync(Seed seed, string sql)
    {
        await using var connection = await fixture.OpenSuperuserAsync(seed.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = "set role evidgate_owner";
        await command.ExecuteNonQueryAsync(Token);
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync(Token);
    }

    private sealed record Seed(string Database, ManualEvidenceSeed World, Guid Script, Guid OtherScript);
}
