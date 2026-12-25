using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// <c>0204_orchestration_hosted_run.sql</c> applied forward onto a database at the previous head: a job and run
/// written before the migration keep <c>executor='agent'</c> and their pool, stay claimable, and only a job with
/// no pool may be hosted.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class HostedJobExecutorMigrationTests
{
    private const string HostedFile = "0204_orchestration_hosted_run.sql";

    private const string Claimable =
        "select count(*) from public.job where state = 'queued' and executor = 'agent' and pool_id is not null";

    private readonly PostgresMigratorFixture _fixture;

    public HostedJobExecutorMigrationTests(PostgresMigratorFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Migration_PreExistingAgentJob_KeepsExecutorAgentAndStaysClaimable_AndHostedJobNeedsNoPool()
    {
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, HostedFile) < 0)]);
        MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);
        var (org, project, run, pool, agentJob) = await SeedAgentJobAsync(database);

        migrations.CopyReal(HostedFile);
        var applied = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([HostedFile], "nothing before it is re-applied");

        var oldJob = await _fixture.ScalarAsync<string>(
            database,
            $"select executor || '|' || coalesce(pool_id::text, 'null') || '|' || state from public.job where id = '{agentJob:D}'");
        oldJob.ShouldBe($"agent|{pool:D}|queued");
        (await _fixture.ScalarAsync<long>(database, Claimable)).ShouldBe(1L);

        var hostedJob = Guid.CreateVersion7();
        await ExecuteAsync(
            database,
            InsertJobSql(hostedJob, org, run, "shard-2", "hosted", "null"));
        (await _fixture.ScalarAsync<string>(
            database, $"select executor || '|' || coalesce(pool_id::text, 'null') from public.job where id = '{hostedJob:D}'"))
            .ShouldBe("hosted|null");

        var refused = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
            database, InsertJobSql(Guid.CreateVersion7(), org, run, "shard-3", "hosted", $"'{pool:D}'")));
        refused.SqlState.ShouldBe("23514");
        refused.ConstraintName.ShouldBe("job_executor_pool_check");
    }

    private async Task<(Guid Org, Guid Project, Guid Run, Guid Pool, Guid Job)> SeedAgentJobAsync(string database)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();
        var manifest = Guid.CreateVersion7();
        var pool = Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        var job = Guid.CreateVersion7();
        const string Hash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        var orgSlug = $"m-{org.ToString("N")[..18]}";
        var projectSlug = $"p-{project.ToString("N")[..18]}";
        var suiteSlug = $"s-{suite.ToString("N")[..18]}";
        await ExecuteAsync(
            database,
            $$"""
             insert into public.organization (id, name, slug) values ('{{org:D}}', 'Migrator', '{{orgSlug}}');
             insert into public.project (id, org_id, name, slug) values ('{{project:D}}', '{{org:D}}', 'Project', '{{projectSlug}}');
             insert into public.suite (id, org_id, project_id, name, slug) values ('{{suite:D}}', '{{org:D}}', '{{project:D}}', 'Suite', '{{suiteSlug}}');
             insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
               values ('{{suiteRevision:D}}', '{{org:D}}', '{{suite:D}}', 1, '{{Hash}}', '{}'::jsonb, '{}'::jsonb);
             insert into public.environment (id, org_id, project_id, environment_key, name)
               values ('{{environment:D}}', '{{org:D}}', '{{project:D}}', 'staging', 'Staging');
             insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by)
               values ('{{environmentRevision:D}}', '{{org:D}}', '{{project:D}}', '{{environment:D}}', 1, '{}'::jsonb, '{}'::jsonb, '{{Hash}}', 'test');
             insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id, shard_plan, matrix, env_needs, planned_count, document, verified_by)
               values ('{{manifest:D}}', '{{org:D}}', '{{project:D}}', '{{Hash}}', 1, '{{suiteRevision:D}}', '{{environmentRevision:D}}', '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, 0, '{}'::jsonb, 'test');
             insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
               values ('{{pool:D}}', '{{org:D}}', 'migrator-pool', 10, '{}'::jsonb);
             insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, purpose, state, collection_deadline_at, late_window_minutes)
               values ('{{run:D}}', '{{org:D}}', '{{project:D}}', '{{manifest:D}}', '{{suiteRevision:D}}', '{{environmentRevision:D}}', 'regular', 'queued', now() + interval '1 hour', 60);
             """);
        await ExecuteAsync(database, InsertJobSql(job, org, run, "shard-1", null, $"'{pool:D}'"));
        return (org, project, run, pool, job);
    }

    private static string InsertJobSql(Guid job, Guid org, Guid run, string shard, string? executor, string pool)
    {
        var executorColumn = executor is null ? string.Empty : ", executor";
        var executorValue = executor is null ? string.Empty : $", '{executor}'";
        return "insert into public.job (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, "
            + $"side_effecting, run_namespace, state, epoch, queue_timeout_at, attempt_count{executorColumn}) "
            + $"values ('{job:D}', '{org:D}', '{run:D}', '{shard}', {pool}, '{{}}'::jsonb, "
            + $"'sha256:{new string('d', 64)}', false, 'run-ns', 'queued', 0, now() + interval '1 hour', 1{executorValue})";
    }

    private async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(database));
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
