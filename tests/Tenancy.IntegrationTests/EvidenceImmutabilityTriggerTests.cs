using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A stored file that left the upload states keeps what a decision reads about it, against every role that can write
/// the row; each refusal is paired with the same statement writing the value the row already has.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EvidenceImmutabilityTriggerTests(PostgresTenancyFixture fixture)
{
    private const string Refusal = "artifact_evidence_immutable";

    private static readonly string ExecutionKey = new('a', 64);

    private static readonly string Digest = "sha256:" + new string('b', 64);

    private static readonly string[] FrozenStates = ["ready", "pending_delete", "rejected", "deleted"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string, string, bool> FrozenColumns => new()
    {
        { "id", "uuidv7()", false },
        { "org_id", "uuidv7()", false },
        { "project_id", "uuidv7()", false },
        { "run_id", "uuidv7()", false },
        { "execution_key", "repeat('f', 64)", false },
        { "attempt_no", "attempt_no + 1", false },
        { "attempt_id", "uuidv7()", true },
        { "manual_run_id", "uuidv7()", false },
        { "manual_run_case_id", "uuidv7()", false },
        { "kind", "'video'", false },
        { "object_key", "object_key || 'x'", false },
        { "media_type", "'text/html'", false },
        { "bytes", "bytes + 1", true },
        { "checksum", "'sha256:' || repeat('e', 64)", false },
        { "file_name", "'other.txt'", false },
        { "created_at", "created_at - interval '1 day'", false },
    };

    [Theory]
    [MemberData(nameof(FrozenColumns))]
    public async Task FrozenEvidence_ColumnRewrite_IsRefusedForTheOwnerAndTheApplication(
        string column, string value, bool applicationMayWrite)
    {
        var seed = await SeedAsync();

        foreach (var state in FrozenStates)
        {
            var artifact = await InsertArtifactAsync(seed, "ready", seed.Attempt);
            await MoveAsync(seed, artifact, state);
            var rewrite = $"update public.artifact set {column} = {value} where id = '{artifact}'";

            (await AsOwnerAsync(seed, $"update public.artifact set {column} = {column} where id = '{artifact}'"))
                .ShouldBe(1, state);
            var before = await RowAsync(seed, artifact);
            var owner = await Should.ThrowAsync<PostgresException>(() => AsOwnerAsync(seed, rewrite));
            owner.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, state);
            owner.MessageText.ShouldBe(Refusal, state);
            (await RowAsync(seed, artifact)).ShouldBe(before, state);

            // The same role on the same row may write an open column, so the refusal below is about this one.
            (await AsApplicationAsync(seed, $"update public.artifact set expires_at = expires_at where id = '{artifact}'"))
                .ShouldBe(1, state);
            before = await RowAsync(seed, artifact);
            var application = await Should.ThrowAsync<PostgresException>(() => AsApplicationAsync(seed, rewrite));
            application.SqlState.ShouldBe(
                applicationMayWrite ? PostgresErrorCodes.CheckViolation : PostgresErrorCodes.InsufficientPrivilege,
                state);
            if (applicationMayWrite)
            {
                application.MessageText.ShouldBe(Refusal, state);
            }

            (await RowAsync(seed, artifact)).ShouldBe(before, state);
        }
    }

    [Fact]
    public async Task ReadyArtifact_ChecksumRewrite_IsRefusedAndKeepsTheDigest()
    {
        var seed = await SeedAsync();
        var artifact = await InsertArtifactAsync(seed, "ready", attempt: null);

        (await AsOwnerAsync(seed, $"update public.artifact set checksum = checksum where id = '{artifact}'")).ShouldBe(1);
        var refused = await Should.ThrowAsync<PostgresException>(() => AsOwnerAsync(
            seed, $"update public.artifact set checksum = 'sha256:' || repeat('e', 64) where id = '{artifact}'"));

        refused.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        refused.MessageText.ShouldBe(Refusal);
        (await fixture.ScalarAsync<string>(seed.Database, $"select checksum from public.artifact where id = '{artifact}'"))
            .ShouldBe(Digest);
    }

    [Fact]
    public async Task ReadyArtifact_FirstAttemptLink_IsAcceptedAndCannotBeMovedOrCleared()
    {
        var seed = await SeedAsync();
        var artifact = await InsertArtifactAsync(seed, "ready", attempt: null);

        (await AsApplicationAsync(seed, Link(artifact, $"'{seed.Attempt}'"))).ShouldBe(1);
        foreach (var other in new[] { $"'{seed.OtherAttempt}'", "null" })
        {
            var refused = await Should.ThrowAsync<PostgresException>(() => AsApplicationAsync(seed, Link(artifact, other)));
            refused.MessageText.ShouldBe(Refusal, other);
        }
    }

    [Theory]
    [InlineData("pending_delete")]
    [InlineData("rejected")]
    [InlineData("deleted")]
    public async Task ArtifactThatLeftReady_FirstAttemptLink_IsRefused(string state)
    {
        var seed = await SeedAsync();
        var artifact = await InsertArtifactAsync(seed, "ready", attempt: null);
        await MoveAsync(seed, artifact, state);

        var refused = await Should.ThrowAsync<PostgresException>(
            () => AsApplicationAsync(seed, Link(artifact, $"'{seed.Attempt}'")));

        refused.MessageText.ShouldBe(Refusal);
    }

    [Fact]
    public async Task ReadyArtifact_LifecycleColumns_StayWritable()
    {
        var seed = await SeedAsync();
        var artifact = await InsertArtifactAsync(seed, "ready", seed.Attempt);

        (await AsApplicationAsync(seed,
            "update public.artifact set scan_state = 'flagged', sensitivity = 'sensitive', expires_at = now(), "
            + $"failure_code = 'secret_detected', object_absent_at = now() where id = '{artifact}'")).ShouldBe(1);
        await MoveAsync(seed, artifact, "deleted");

        (await StateAsync(seed, artifact)).ShouldBe("deleted");
        var rejected = await InsertArtifactAsync(seed, "ready", attempt: null);
        await MoveAsync(seed, rejected, "rejected");
        (await StateAsync(seed, rejected)).ShouldBe("rejected");
    }

    [Theory]
    [InlineData("pending_upload")]
    [InlineData("uploaded")]
    public async Task UploadingArtifact_SizeAndAttemptLink_StayWritable(string state)
    {
        var seed = await SeedAsync();
        var artifact = await InsertArtifactAsync(seed, state, attempt: null);

        (await AsApplicationAsync(seed, $"update public.artifact set bytes = bytes + 1 where id = '{artifact}'"))
            .ShouldBe(1);
        (await AsApplicationAsync(seed, Link(artifact, $"'{seed.Attempt}'"))).ShouldBe(1);
        (await AsApplicationAsync(seed, Link(artifact, $"'{seed.OtherAttempt}'"))).ShouldBe(1);
    }

    private static string Link(Guid artifact, string attempt) =>
        $"update public.artifact set attempt_id = {attempt} where id = '{artifact}'";

    private async Task<Seed> SeedAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        await fixture.ExecuteAsync(
            database,
            $"insert into public.organization (id, name, slug) values ('{org}', 'immutability', '{Unique.Slug("org")}'); "
            + "insert into public.project (id, org_id, name, slug) "
            + $"values ('{Guid.CreateVersion7()}', '{org}', 'immutability', '{Unique.Slug("project")}')");
        var run = await RunRowSeeder.SeedRunAsync(fixture, database, org);
        var seed = new Seed(database, org, run, Guid.CreateVersion7(), Guid.CreateVersion7());

        await fixture.ExecuteAsync(
            database,
            "insert into public.planned_execution (id, org_id, run_id, execution_key, case_revision_id, variant_hash, "
            + $"target_env, shard_id, required) select uuidv7(), '{org}', '{run}', '{ExecutionKey}', id, "
            + $"'{Digest}', 'staging', 'shard-1', true from public.test_revision where org_id = '{org}' limit 1");
        foreach (var (attempt, number) in new[] { (seed.Attempt, 1), (seed.OtherAttempt, 2) })
        {
            await fixture.ExecuteAsync(
                database,
                "insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, "
                + $"normalized_status) select '{attempt}', '{org}', '{run}', '{ExecutionKey}', id, {number}, 'passed', "
                + $"'passed' from public.test_case where org_id = '{org}' limit 1");
        }

        return seed;
    }

    private async Task<Guid> InsertArtifactAsync(Seed seed, string state, Guid? attempt)
    {
        var id = Guid.CreateVersion7();
        var link = attempt is { } value ? $"'{value}'" : "null";

        await fixture.ExecuteAsync(
            seed.Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, "
            + "object_key, media_type, bytes, checksum, sensitivity, scan_state, state) "
            + $"select '{id}', r.org_id, r.project_id, r.id, '{ExecutionKey}', 1, {link}, 'trace', "
            + $"'pending/{seed.Org}/{id}', 'application/zip', 12, '{Digest}', 'normal', 'pending', '{state}' "
            + $"from public.run r where r.id = '{seed.Run}'");

        return id;
    }

    /// <summary>Walks a ready row to <paramref name="state"/> along the transitions the shipped writers take.</summary>
    private async Task MoveAsync(Seed seed, Guid artifact, string state)
    {
        string[] steps = state switch
        {
            "ready" => [],
            "deleted" => ["pending_delete", "deleted"],
            _ => [state],
        };
        foreach (var step in steps)
        {
            (await AsApplicationAsync(seed, $"update public.artifact set state = '{step}' where id = '{artifact}'"))
                .ShouldBe(1);
        }
    }

    private Task<string> RowAsync(Seed seed, Guid artifact) =>
        fixture.ScalarAsync<string>(
            seed.Database, $"select to_jsonb(a)::text from public.artifact a where a.id = '{artifact}'");

    private Task<string> StateAsync(Seed seed, Guid artifact) =>
        fixture.ScalarAsync<string>(seed.Database, $"select state from public.artifact where id = '{artifact}'");

    private async Task<int> AsApplicationAsync(Seed seed, string sql)
    {
        await using var scope = await TenantScope.BeginAsync(fixture.AppConnectionString(seed.Database), seed.Org);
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

    private sealed record Seed(string Database, Guid Org, Guid Run, Guid Attempt, Guid OtherAttempt);
}
