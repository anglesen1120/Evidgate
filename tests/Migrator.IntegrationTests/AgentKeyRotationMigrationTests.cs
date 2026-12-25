using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// The agent key rotation migration applies over a head-minus-one database holding active, revoked and expired
/// identities and leaves every existing row without a rotation (both columns null), with the new constraints.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class AgentKeyRotationMigrationTests
{
    private const string KeyFile = "0203_identity_agent_key_rotation.sql";

    private readonly PostgresMigratorFixture _fixture;

    public AgentKeyRotationMigrationTests(PostgresMigratorFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Upgrade_OverExistingIdentities_AddsTheRotationColumnsAndLeavesRowsUnrotated()
    {
        var token = TestContext.Current.CancellationToken;
        var database = await _fixture.CreateDatabaseAsync();
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames.Where(name => string.CompareOrdinal(name, KeyFile) < 0)]);
        MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);

        var orgId = Guid.CreateVersion7();
        var activeId = Guid.CreateVersion7();
        var revokedId = Guid.CreateVersion7();
        var expiredId = Guid.CreateVersion7();
        await SeedIdentitiesAsync(database, orgId, activeId, revokedId, expiredId, token);

        migrations.CopyReal(KeyFile);
        var applied = MigratorHarness.Run(migrations.Path, _fixture.OwnerConnectionString(database));
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);

        await AssertRowsKeptAsync(database, orgId, activeId, revokedId, expiredId, token);
        await AssertConstraintsAsync(database, token);
    }

    private Task SeedIdentitiesAsync(
        string database, Guid orgId, Guid activeId, Guid revokedId, Guid expiredId, CancellationToken token) =>
        ExecuteAsync(
            database,
            """
            insert into public.organization (id, slug, name) values (@org, 'rotate-migration', 'Rotate migration');
            insert into public.membership (id, org_id, invited_email, status)
            values (@membership, @org, 'migration@example.test', 'active');
            insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
            values (@pool, @org, 'migration-pool', 1, '{}'::jsonb);
            insert into public.service_identity
                (id, org_id, pool_id, name, public_key, expires_at, revoked_at, created_by, created_at)
            values
                (@active, @org, @pool, 'active', @key, '2026-12-30 12:00+00', null,
                 @membership, '2026-12-20 12:00+00'),
                (@revoked, @org, @pool, 'revoked', @key, '2026-12-30 12:00+00', '2026-12-21 12:00+00',
                 @membership, '2026-12-20 12:00+00'),
                (@expired, @org, @pool, 'expired', @key, '2026-12-02 12:00+00', null,
                 @membership, '2026-12-01 12:00+00');
            """,
            [
                ("org", orgId),
                ("membership", Guid.CreateVersion7()),
                ("pool", Guid.CreateVersion7()),
                ("active", activeId),
                ("revoked", revokedId),
                ("expired", expiredId),
                ("key", new byte[91]),
            ],
            token);

    private async Task AssertRowsKeptAsync(
        string database, Guid orgId, Guid activeId, Guid revokedId, Guid expiredId, CancellationToken token)
    {
        (await ScalarAsync(
            database,
            "select count(*) from public.service_identity where org_id = @org and rotated_to_id is null and rotation_ends_at is null",
            [("org", orgId)],
            token)).ShouldBe(3, "the migration leaves every existing identity unrotated");
        (await ScalarAsync(
            database,
            "select count(*) from public.service_identity where id = @id and revoked_at = '2026-12-21 12:00+00'",
            [("id", revokedId)],
            token)).ShouldBe(1, "a revoked identity keeps its revocation");
        (await ScalarAsync(
            database,
            "select count(*) from public.service_identity where id = @id and expires_at = '2026-12-02 12:00+00' and revoked_at is null",
            [("id", expiredId)],
            token)).ShouldBe(1, "an expired identity keeps its expiry and stays unrevoked");
        (await ScalarAsync(
            database,
            "select count(*) from public.service_identity where id = @id and expires_at = '2026-12-30 12:00+00' and revoked_at is null",
            [("id", activeId)],
            token)).ShouldBe(1, "an active identity stays active");
    }

    private async Task AssertConstraintsAsync(string database, CancellationToken token)
    {
        (await ScalarAsync(
            database,
            "select count(*) from pg_constraint where conname = 'service_identity_rotation_check'",
            [],
            token)).ShouldBe(1);
        (await ScalarAsync(
            database,
            "select count(*) from pg_constraint where conname = 'service_identity_rotated_to_fk'",
            [],
            token)).ShouldBe(1);
        (await ScalarAsync(
            database,
            "select count(*) from pg_indexes where indexname = 'service_identity_org_rotated_to_key'",
            [],
            token)).ShouldBe(1);
    }

    private async Task ExecuteAsync(
        string database,
        string sql,
        (string Name, object Value)[] parameters,
        CancellationToken token)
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

    private async Task<long> ScalarAsync(
        string database,
        string sql,
        (string Name, object Value)[] parameters,
        CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(database));
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync(token))!;
    }
}
