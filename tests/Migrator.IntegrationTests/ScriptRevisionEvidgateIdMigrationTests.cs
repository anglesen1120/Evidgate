using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// <c>0206_authoring_script_revision_evidgate_id.sql</c> applied onto a database at the migration before it: a
/// revision approved earlier keeps the <c>evidgate_id</c> its stored bytes carry (the server's case id), while the
/// column stops being generated.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class ScriptRevisionEvidgateIdMigrationTests
{
    private const string ColumnFile = "0206_authoring_script_revision_evidgate_id.sql";
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private readonly PostgresMigratorFixture _fixture;

    public ScriptRevisionEvidgateIdMigrationTests(PostgresMigratorFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Migration_From0204_KeepsTheStoredEvidgateIdOfAnApprovedRevision()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, ColumnFile) < 0)]);
        MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);
        var testCase = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();
        await SeedRevisionAsync(database, testCase, revision, token);
        (await EvidgateIdAsync(database, revision, token)).ShouldBe(testCase.ToString("D"), "the old column is generated");

        migrations.CopyReal(ColumnFile);
        var applied = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));

        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([ColumnFile], "nothing before it is re-applied");
        (await EvidgateIdAsync(database, revision, token)).ShouldBe(testCase.ToString("D"));
        (await ScalarAsync<string>(
            database,
            "select is_generated from information_schema.columns "
            + "where table_schema = 'public' and table_name = 'script_revision' and column_name = 'evidgate_id'",
            [],
            token)).ShouldBe("NEVER");
    }

    private Task<string> EvidgateIdAsync(string database, Guid revision, CancellationToken token) =>
        ScalarAsync<string>(
            database, "select evidgate_id from public.script_revision where id = @id", [("id", revision)], token);

    private async Task SeedRevisionAsync(string database, Guid testCase, Guid revision, CancellationToken token)
    {
        var org = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(database));
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText =
            """
            insert into public.organization (id, name, slug) values (@org, 'Org', 'evidgate-id-org');
            insert into public.project (id, org_id, name, slug) values (@project, @org, 'Project', 'evidgate-id-prj');
            insert into public.membership (id, org_id, invited_email) values (@member, @org, 'm@example.test');
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values (@node, @org, @project, null, 'module', 'Node', 0);
            insert into public.checklist_item
              (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values (@item, @org, @project, @node, 'Item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case
              (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values (@manual, @org, @project, @item, 'GEN-001', 'Case', '{}'::jsonb, 'high', 'approved', 'manual');
            insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit)
            values (@test_case, @org, @project, @annotation, 'Catalog case', 'playwright', 'abcdef0');
            insert into public.generated_script
              (id, org_id, project_id, manual_test_case_id, manual_case_version_no, test_case_id, environment_name,
               environment_url_hash, state, content, content_hash, lint_state, bound_count, unbound_count,
               not_applicable_count, created_by)
            values (@script, @org, @project, @manual, 1, @test_case, 'staging', @hash, 'draft', '// probe', @hash,
                    'unavailable', 1, 0, 0, @member);
            insert into public.script_revision
              (id, org_id, project_id, script_id, manual_test_case_id, manual_case_version_no, test_case_id,
               content, content_hash, lint_state, approved_by)
            values (@revision, @org, @project, @script, @manual, 1, @test_case, '// probe', @hash,
                    'unavailable', @member);
            """;
        command.Parameters.AddWithValue("org", org);
        command.Parameters.AddWithValue("test_case", testCase);
        command.Parameters.AddWithValue("revision", revision);
        command.Parameters.AddWithValue("hash", Hash);
        command.Parameters.AddWithValue("annotation", Guid.CreateVersion7());
        foreach (var name in new[] { "project", "member", "node", "item", "manual", "script" })
        {
            command.Parameters.AddWithValue(name, Guid.CreateVersion7());
        }

        await command.ExecuteNonQueryAsync(token);
    }

    private async Task<T> ScalarAsync<T>(
        string database, string sql, (string Name, object Value)[] parameters, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(database));
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(token))!;
    }
}
