using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// <c>0202_orchestration_job_ending.sql</c> applied onto a database at 0201: a finished job and its producer slots
/// (one closed with <c>shard_timeout</c>, one open) keep their values, the new <c>finish_reason</c> is null on the old
/// row, and the widened slot check accepts <c>setup_error</c>.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class JobEndingMigrationTests
{
    private const string EndingFile = "0202_orchestration_job_ending.sql";

    private readonly PostgresMigratorFixture _fixture;

    public JobEndingMigrationTests(PostgresMigratorFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Migration_From0201_KeepsJobAndSlotRows_AndAddsNullFinishReason()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, EndingFile) < 0)]);
        MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);

        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();
        var manifest = Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        var pool = Guid.CreateVersion7();
        var job = Guid.CreateVersion7();
        var closedSlot = Guid.CreateVersion7();
        var openSlot = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            """
            insert into public.organization (id, slug, name) values (@org, 'ending', 'ending');
            insert into public.project (id, org_id, name, slug) values (@project, @org, 'ending', 'ending');
            insert into public.suite (id, org_id, project_id, name, slug)
              values (@suite, @org, @project, 'ending', 'ending-suite');
            insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
              values (@sr, @org, @suite, 1, 'sha256:' || repeat('a', 64), '{"kind":"none"}', '{"max_retries":0}');
            insert into public.environment (id, org_id, project_id, environment_key, name)
              values (@env, @org, @project, 'staging', 'Staging');
            insert into public.environment_revision
              (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by)
              values (@er, @org, @project, @env, 1, '{}', '{}', 'sha256:' || repeat('c', 64), 'probe');
            insert into public.manifest
              (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id,
               shard_plan, matrix, env_needs, planned_count, document, verified_by)
              values (@manifest, @org, @project, 'sha256:' || repeat('d', 64), 1, @sr, @er,
                      '{}', '{}', '{}', 0, '{}', 'probe');
            insert into public.run
              (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
               collection_deadline_at, late_window_minutes)
              values (@run, @org, @project, @manifest, @sr, @er, now() + interval '2 hours', 1440);
            insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
              values (@pool, @org, 'ending-pool', 1, '{}');
            insert into public.job
              (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting, run_namespace)
              values (@job, @org, @run, 'shard-1', @pool, '{}', 'sha256:' || repeat('e', 64), false, 'ns-ending');
            update public.job set state = 'leased', epoch = 1 where id = @job;
            update public.job set state = 'finished' where id = @job;
            insert into public.producer_slot
              (id, org_id, run_id, shard_index, producer_id, closed_at, declared_last_sequence, declared_count, stopped_by)
              values (@closed, @org, @run, 1, 'shard-1', now(), 7, 7, 'shard_timeout'),
                     (@open, @org, @run, 2, 'shard-2', null, null, null, null);
            """,
            [("org", org), ("project", project), ("suite", suite), ("sr", suiteRevision), ("env", environment),
             ("er", environmentRevision), ("manifest", manifest), ("run", run), ("pool", pool), ("job", job),
             ("closed", closedSlot), ("open", openSlot)],
            token);

        migrations.CopyReal(EndingFile);
        var applied = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));

        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([EndingFile], "nothing before it is re-applied");
        (await ScalarAsync<string>(
            database,
            "select state || '|' || epoch || '|' || coalesce(finish_reason, '<null>') from public.job where id = @job",
            [("job", job)],
            token)).ShouldBe("finished|1|<null>");
        (await ScalarAsync<string>(
            database,
            "select coalesce(stopped_by, '<null>') || '|' || declared_last_sequence || '|' || declared_count || '|' "
            + "|| (closed_at is not null) from public.producer_slot where id = @slot",
            [("slot", closedSlot)],
            token)).ShouldBe("shard_timeout|7|7|true");
        (await ScalarAsync<string>(
            database,
            "select coalesce(stopped_by, '<null>') || '|' || coalesce(declared_last_sequence::text, '<null>') || '|' "
            + "|| (closed_at is not null) from public.producer_slot where id = @slot",
            [("slot", openSlot)],
            token)).ShouldBe("<null>|<null>|false");
        (await ScalarAsync<string>(
            database,
            "select pg_get_constraintdef(oid) from pg_constraint where conname = 'producer_slot_stopped_by_check'",
            [],
            token)).ShouldContain("setup_error");
        (await ScalarAsync<long>(
            database,
            "select count(*) from pg_constraint where conname = 'job_finish_reason_check' and convalidated",
            [],
            token)).ShouldBe(1L);
    }

    private async Task ExecuteAsync(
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
