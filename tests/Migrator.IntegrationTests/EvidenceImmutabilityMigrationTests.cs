using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// The upgrade of a database that already holds evidence: the rows stay byte-identical, the artifacts become guarded,
/// and the two ordering columns stay empty for what was written before them.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class EvidenceImmutabilityMigrationTests
{
    private const string Migration = "0208_evidence_immutability.sql";

    private const string Rows = """
        select (select string_agg(to_jsonb(a)::text, E'\n' order by a.id) from public.artifact a)
            || E'\n' || (select string_agg((to_jsonb(c) - 'write_seq')::text, E'\n' order by c.id) from public.case_attempt c)
            || E'\n' || (select string_agg((to_jsonb(r) - 'attempt_watermark')::text, E'\n' order by r.id) from public.evidence_revision r)
        """;

    private readonly PostgresMigratorFixture _fixture;

    public EvidenceImmutabilityMigrationTests(PostgresMigratorFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_DatabaseWithReadyEvidence_LeavesTheRowsAsTheyWereAndGuardsThem()
    {
        var database = await PreviousHeadAsync();
        var seed = await SeedAsync(database);
        var before = await _fixture.ScalarAsync<string>(database, Rows);

        var applied = RunHead(database);

        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([Migration]);
        (await _fixture.ScalarAsync<string>(database, Rows)).ShouldBe(before);
        (await _fixture.ScalarAsync<long>(database, "select count(*) from public.case_attempt where write_seq is null"))
            .ShouldBe(1L);
        (await _fixture.ScalarAsync<long>(database,
            "select count(*) from public.evidence_revision where attempt_watermark is null")).ShouldBe(1L);

        foreach (var artifactId in new[] { seed.Unresolved, seed.Resolved })
        {
            var refused = await Should.ThrowAsync<PostgresException>(() => ExecuteAsync(
                database, $"update public.artifact set checksum = 'sha256:' || repeat('e', 64) where id = '{artifactId}'"));
            refused.MessageText.ShouldBe("artifact_evidence_immutable");
        }

        (await ExecuteAsync(database,
            $"update public.artifact set attempt_id = '{seed.Attempt}' where id = '{seed.Unresolved}'")).ShouldBe(1);
    }

    [Fact]
    public async Task Migration_AttemptWrittenAfterIt_IsNumberedByTheDatabaseWhateverTheWriterSends()
    {
        var database = await PreviousHeadAsync();
        var seed = await SeedAsync(database);
        var applied = RunHead(database);
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);

        // The parents are not seeded, so the keys go: only what the insert trigger writes is under test.
        await ExecuteAsync(database,
            "alter table public.case_attempt drop constraint case_attempt_run_fk, "
            + "drop constraint case_attempt_planned_execution_fk, drop constraint case_attempt_case_fk");
        await ExecuteAsync(database, AttemptInsert(seed.Org, Guid.CreateVersion7(), seed.Run, attemptNo: 2, writeSeq: "900"));
        await ExecuteAsync(database, AttemptInsert(seed.Org, Guid.CreateVersion7(), seed.Run, attemptNo: 3, writeSeq: "null"));

        (await _fixture.ScalarAsync<string>(database,
            "select string_agg(attempt_no || ':' || coalesce(write_seq::text, '-'), ',' order by attempt_no) "
            + "from public.case_attempt")).ShouldBe("1:-,2:1,3:2");
        (await _fixture.ScalarAsync<bool>(database,
            "select has_sequence_privilege('evidgate_app', 'evidgate.case_attempt_write_seq', 'usage')")).ShouldBeTrue();
    }

    private static string AttemptInsert(Guid org, Guid id, Guid run, int attemptNo, string writeSeq) =>
        "insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, "
        + $"normalized_status, write_seq) values ('{id}', '{org}', '{run}', repeat('a', 64), '{Guid.CreateVersion7()}', "
        + $"{attemptNo}, 'passed', 'passed', {writeSeq})";

    /// <summary>Two ready files (one linked to its attempt, one not), that attempt and one revision, parents skipped.</summary>
    private async Task<Seed> SeedAsync(string database)
    {
        var seed = new Seed(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        string Artifact(Guid id, string attempt) =>
            $"('{id}', '{seed.Org}', '{Guid.CreateVersion7()}', '{seed.Run}', repeat('a', 64), 1, {attempt}, 'trace', "
            + $"'pending/{seed.Org}/{id}', 'application/zip', 12, 'sha256:' || repeat('b', 64), 'normal', 'clean', 'ready')";

        await ExecuteAsync(
            database,
            $"""
            set session_replication_role = replica;
            insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
              values ('{seed.Attempt}', '{seed.Org}', '{seed.Run}', repeat('a', 64), '{Guid.CreateVersion7()}', 1, 'passed', 'passed');
            insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, object_key,
              media_type, bytes, checksum, sensitivity, scan_state, state)
              values {Artifact(seed.Unresolved, "null")}, {Artifact(seed.Resolved, $"'{seed.Attempt}'")};
            insert into public.evidence_revision (id, org_id, run_id, revision_no, completeness, event_watermark, manifest_hash)
              values ('{Guid.CreateVersion7()}', '{seed.Org}', '{seed.Run}', 1, 'complete', 1, 'sha256:m');
            """);

        return seed;
    }

    private async Task<int> ExecuteAsync(string database, string sql)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteNonQueryAsync(Token);
    }

    private async Task<string> PreviousHeadAsync()
    {
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, Migration) < 0)]);
        var outcome = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));
        outcome.ExitCode.ShouldBe(MigratorExitCodes.Success, outcome.Transcript);
        return database;
    }

    private RunOutcome RunHead(string database)
    {
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, Migration) <= 0)]);
        return MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));
    }

    private sealed record Seed(Guid Org, Guid Run, Guid Unresolved, Guid Resolved, Guid Attempt);
}
