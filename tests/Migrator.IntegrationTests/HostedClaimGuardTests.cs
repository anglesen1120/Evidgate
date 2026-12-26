using Evidgate.Migrator;
using Npgsql;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// What the row guards keep fixed for every writer, the superuser included: who holds a hosted lease and under which
/// key, and a worker's key, lifetime and revocation.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class HostedClaimGuardTests(PostgresMigratorFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task JobLease_HostedHolderAndClaimKey_NeverChange()
    {
        var database = await MigratedAsync();
        var owner = fixture.OwnerConnectionString(database);
        var seeded = await HostedJobSeed.AgentJobAsync(owner);
        var holder = await HostedJobSeed.HostedWorkerAsync(owner);
        var other = await HostedJobSeed.HostedWorkerAsync(owner);
        var job = Guid.CreateVersion7();
        var lease = Guid.CreateVersion7();
        await HostedJobSeed.ExecuteAsync(
            owner, HostedJobSeed.InsertJob(job, seeded.Org, seeded.Run, "shard-2", "hosted", "null"));
        (await HostedJobSeed.ExecuteInTenantAsync(
            fixture.AppConnectionString(database),
            seeded.Org,
            "insert into public.job_lease (id, org_id, job_id, hosted_worker_id, claim_key, epoch, leased_at, "
            + $"heartbeat_at, expires_at) values ('{lease:D}', '{seeded.Org:D}', '{job:D}', '{holder:D}', 'key', 1, "
            + "now(), now(), now() + interval '60 seconds')")).ShouldBe(1);

        foreach (var change in new[] { $"hosted_worker_id = '{other:D}'", "claim_key = 'another'" })
        {
            var refused = await RefusedAsync(database, $"update public.job_lease set {change} where id = '{lease:D}'");
            refused.MessageText.ShouldStartWith("job_lease_immutable", customMessage: change);
        }

        // Positive control: the holder's own columns still move.
        await ExecuteAsync(database, $"update public.job_lease set heartbeat_at = now() where id = '{lease:D}'");
    }

    [Fact]
    public async Task HostedWorker_KeyAndLifetimeNeverChange_AndARevocationIsFinal()
    {
        var database = await MigratedAsync();
        var worker = await HostedJobSeed.HostedWorkerAsync(fixture.OwnerConnectionString(database));
        var row = $"where id = '{worker:D}'";

        foreach (var change in new[]
                 {
                     "public_key = decode(repeat('01', 91), 'hex')",
                     "expires_at = expires_at + interval '1 day'",
                 })
        {
            var refused = await RefusedAsync(database, $"update public.hosted_worker set {change} {row}");
            refused.MessageText.ShouldStartWith("hosted_worker_immutable", customMessage: change);
        }

        // Positive control: the one change a worker has.
        await ExecuteAsync(
            database, $"update public.hosted_worker set state = 'revoked', revoked_at = now() {row}");

        var revived = await RefusedAsync(
            database, $"update public.hosted_worker set state = 'active', revoked_at = null {row}");
        revived.MessageText.ShouldStartWith("hosted_worker_revoked_final");
    }

    private Task<PostgresException> RefusedAsync(string database, string sql) =>
        Should.ThrowAsync<PostgresException>(() => ExecuteAsync(database, sql), sql);

    private async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = await fixture.OpenSuperuserAsync(database);
        await using var command = new NpgsqlCommand(sql, connection);
        (await command.ExecuteNonQueryAsync(Token)).ShouldBe(1, sql);
    }

    private async Task<string> MigratedAsync()
    {
        var database = await fixture.CreateDatabaseAsync();
        MigratorHarness.Run(PostgresMigratorFixture.RepoMigrationsPath, fixture.OwnerConnectionString(database))
            .ExitCode.ShouldBe(MigratorExitCodes.Success);
        await fixture.EnableApplicationLoginsAsync(database);
        return database;
    }
}
