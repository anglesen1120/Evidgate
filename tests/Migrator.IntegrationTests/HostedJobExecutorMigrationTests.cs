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
        var (org, _, run, pool, agentJob) = await HostedJobSeed.AgentJobAsync(_fixture.OwnerConnectionString(database));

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
        await HostedJobSeed.ExecuteAsync(
            _fixture.OwnerConnectionString(database),
            HostedJobSeed.InsertJob(hostedJob, org, run, "shard-2", "hosted", "null"));
        (await _fixture.ScalarAsync<string>(
            database, $"select executor || '|' || coalesce(pool_id::text, 'null') from public.job where id = '{hostedJob:D}'"))
            .ShouldBe("hosted|null");

        var refused = await Should.ThrowAsync<PostgresException>(() => HostedJobSeed.ExecuteAsync(
            _fixture.OwnerConnectionString(database),
            HostedJobSeed.InsertJob(Guid.CreateVersion7(), org, run, "shard-3", "hosted", $"'{pool:D}'")));
        refused.SqlState.ShouldBe("23514");
        refused.ConstraintName.ShouldBe("job_executor_pool_check");
    }
}
