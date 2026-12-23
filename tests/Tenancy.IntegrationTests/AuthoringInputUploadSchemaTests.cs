using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Migration 0165's run-scope rules as the app role (with the tenant scope set) and past it: a new requirement
/// row cannot name a run, a run-bound kind cannot drop its run, and an old run-bound requirement row stays updatable.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringInputUploadSchemaTests(PostgresTenancyFixture fixture)
{
    private const string ExecutionKey = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public async Task RequirementKindWithARun_IsRefused_AsAppRole()
    {
        var (database, org, project) = await SeedAsync();
        var run = await RunRowSeeder.SeedRunAsync(fixture, database, org);
        var id = Guid.CreateVersion7();
        var key = $"org/{org}/project/{project}/run/{run}/attempt/{ExecutionKey}/1/{id}";

        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org, project);
        var error = await scope.CaptureErrorAsync(
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, bytes, checksum, sensitivity, scan_state, state) "
            + "values (@id, @org_id, @project_id, @run_id, @execution_key, 1, 'requirement_document', @object_key, "
            + "'application/pdf', 10, 'sha256:" + new string('a', 64) + "', 'sensitive', 'pending', 'pending_upload')",
            ("id", id), ("org_id", org), ("project_id", project), ("run_id", run),
            ("execution_key", ExecutionKey), ("object_key", key));

        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        error.MessageText.ShouldContain("artifact_requirement_run_bound");
    }

    [Fact]
    public async Task RunLessRequirementRow_CannotGainARun()
    {
        var (database, org, project) = await SeedAsync();
        var run = await RunRowSeeder.SeedRunAsync(fixture, database, org);
        var id = Guid.CreateVersion7();
        var inputKey = $"org/{org}/project/{project}/input/{id}";
        var runKey = $"org/{org}/project/{project}/run/{run}/attempt/{ExecutionKey}/1/{id}";
        await fixture.ExecuteAsync(
            database,
            "insert into public.artifact (id, org_id, project_id, kind, object_key, media_type, bytes, checksum, "
            + "sensitivity, scan_state, state) "
            + $"values ('{id}', '{org}', '{project}', 'requirement_document', '{inputKey}', 'application/pdf', 10, "
            + $"'sha256:{new string('a', 64)}', 'sensitive', 'pending', 'pending_upload')");
        var move = $"update public.artifact set run_id = '{run}', execution_key = '{ExecutionKey}', attempt_no = 1, "
            + $"object_key = '{runKey}' where id = '{id}'";

        // The trigger answers for a role that may write these columns; the app role holds no grant on them at all.
        var guarded = await Should.ThrowAsync<PostgresException>(() => fixture.ExecuteAsync(database, move));
        guarded.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        guarded.MessageText.ShouldContain("artifact_requirement_run_bound");

        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org, project);
        (await scope.CaptureErrorAsync(move)).SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RunBoundKindWithoutARun_IsRefused_AsAppRole()
    {
        var (database, org, project) = await SeedAsync();
        var id = Guid.CreateVersion7();
        var key = $"pending/{org}/{id}";

        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org, project);
        var error = await scope.CaptureErrorAsync(
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, bytes, checksum, sensitivity, scan_state, state) "
            + "values (@id, @org_id, @project_id, null, null, null, 'trace', @object_key, "
            + "'application/zip', 10, 'sha256:" + new string('a', 64) + "', 'normal', 'pending', 'pending_upload')",
            ("id", id), ("org_id", org), ("project_id", project), ("object_key", key));

        error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        error.ConstraintName.ShouldBe("artifact_run_scope_check");
    }

    [Fact]
    public async Task OldRunBoundRequirementRow_StaysUpdatable_AsAppRole()
    {
        var (database, org, project) = await SeedAsync();
        var run = await RunRowSeeder.SeedRunAsync(fixture, database, org);
        var id = Guid.CreateVersion7();
        var key = $"org/{org}/project/{project}/run/{run}/attempt/{ExecutionKey}/1/{id}";

        await fixture.ExecuteAsync(
            database,
            $"""
             alter table public.artifact disable trigger artifact_requirement_run_guard_insert_trg;
             insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key,
                 media_type, bytes, checksum, sensitivity, scan_state, state)
             values ('{id}', '{org}', '{project}', '{run}', '{ExecutionKey}', 1, 'requirement_document', '{key}',
                 'application/pdf', 10, 'sha256:{new string('a', 64)}', 'sensitive', 'pending', 'pending_upload');
             alter table public.artifact enable trigger artifact_requirement_run_guard_insert_trg;
             """);
        (await fixture.ScalarAsync<int>(database, $"select count(*)::int from public.artifact where id = '{id}'"))
            .ShouldBe(1, "the owner insert with the guard trigger off must land the legacy row");

        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(database), org, project);
        var updated = await scope.ExecuteAsync(
            "update public.artifact set state = 'rejected', failure_code = 'object_missing' where id = @id",
            ("id", id));
        await scope.CommitAsync();

        updated.ShouldBe(1, "a lifecycle update of an old run-bound requirement row must not be blocked");
        (await fixture.ScalarAsync<string>(database, $"select state from public.artifact where id = '{id}'"))
            .ShouldBe("rejected");
    }

    private async Task<(string Database, Guid Org, Guid Project)> SeedAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var user = Guid.CreateVersion7();
        await using var api = TenancyApiFactory.RealResolver(fixture.AppConnectionString(database));
        using var client = api.CreateClient();
        var org = await CreateOrgAsync(client, user, Unique.Slug("schema"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("schema-docs"));
        return (database, org, project);
    }
}
