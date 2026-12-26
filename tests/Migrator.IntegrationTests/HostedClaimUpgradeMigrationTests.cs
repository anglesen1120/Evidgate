using Evidgate.Migrator;
using Shouldly;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>
/// <c>0208_orchestration_hosted_claim.sql</c> applied onto a database where an agent holds a live lease: the row is
/// kept, the statements an older API instance runs still heartbeat, claim and complete, and nothing hosted appears.
/// </summary>
[Collection(MigratorPostgresSuite.Name)]
[Trait("Category", "Docker")]
public sealed class HostedClaimUpgradeMigrationTests(PostgresMigratorFixture fixture, ITestOutputHelper output)
{
    private const string ClaimFile = "0208_orchestration_hosted_claim.sql";

    [Fact]
    public async Task Migration_LiveAgentLease_KeepsHeartbeatingAndAnAgentStillClaims()
    {
        var database = await fixture.CreateDatabaseAsync();
        var owner = fixture.OwnerConnectionString(database);
        using var migrations = TempMigrations.Create();
        migrations.CopyReal([.. PostgresMigratorFixture.RealMigrationFileNames
            .Where(name => string.CompareOrdinal(name, ClaimFile) < 0)]);
        MigratorHarness.Run(migrations.Path, owner).ExitCode.ShouldBe(MigratorExitCodes.Success);
        await fixture.EnableApplicationLoginsAsync(database);
        var app = fixture.AppConnectionString(database);

        var seeded = await HostedJobSeed.AgentJobAsync(owner);
        var identity = await HostedJobSeed.ServiceIdentityAsync(owner, seeded);
        var lease = await ClaimAsync(app, seeded, identity, seeded.Job);
        (await HeartbeatAsync(app, seeded.Org, lease)).ShouldBe(1);
        var before = await LeaseRowAsync(database, lease);
        output.WriteLine($"lease before {ClaimFile}: {before}");

        migrations.CopyReal(ClaimFile);
        var applied = MigratorHarness.Run(migrations.Path, owner);
        applied.ExitCode.ShouldBe(MigratorExitCodes.Success, applied.Transcript);
        applied.Result.AppliedNow.ShouldBe([ClaimFile], "nothing before it is re-applied");
        output.WriteLine($"lease after {ClaimFile}: {await LeaseRowAsync(database, lease)}");

        (await fixture.ScalarAsync<bool>(
            database,
            $"select service_identity_id = '{identity:D}' and hosted_worker_id is null and claim_key is null "
            + $"and outcome = 'active' from public.job_lease where id = '{lease:D}'")).ShouldBeTrue();
        var heartbeatBefore = await HeartbeatAtAsync(database, lease);
        (await HeartbeatAsync(app, seeded.Org, lease)).ShouldBe(1, "the lease taken before the migration lives on");
        (await HeartbeatAtAsync(database, lease)).ShouldBeGreaterThan(heartbeatBefore);
        output.WriteLine($"lease after one more heartbeat: {await LeaseRowAsync(database, lease)}");

        // The claim statements name none of the new columns, as the instance still being replaced sends them.
        var second = Guid.CreateVersion7();
        await HostedJobSeed.ExecuteAsync(
            owner,
            HostedJobSeed.InsertJob(second, seeded.Org, seeded.Run, "shard-2", "agent", $"'{seeded.Pool:D}'"));
        var taken = await ClaimAsync(app, seeded, identity, second);
        (await HeartbeatAsync(app, seeded.Org, taken)).ShouldBe(1);
        (await HostedJobSeed.ExecuteInTenantAsync(
            app, seeded.Org, $"update public.job_lease set outcome = 'completed' where id = '{lease:D}'")).ShouldBe(1);
    }

    private static async Task<Guid> ClaimAsync(string app, SeededAgentJob seeded, Guid identity, Guid job)
    {
        var lease = Guid.CreateVersion7();
        (await HostedJobSeed.ExecuteInTenantAsync(
            app,
            seeded.Org,
            $"""
             with claimed as (
               update public.job set state = 'leased', epoch = epoch + 1, execution_timeout_at = now() + interval '1 hour'
                where org_id = '{seeded.Org:D}' and id = '{job:D}' and state = 'queued'
               returning id, org_id, epoch)
             insert into public.job_lease
                    (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
             select '{lease:D}', org_id, id, '{identity:D}', epoch, now(), now(), now() + interval '60 seconds'
               from claimed
             """)).ShouldBe(1);
        return lease;
    }

    private static Task<int> HeartbeatAsync(string app, Guid org, Guid lease) =>
        HostedJobSeed.ExecuteInTenantAsync(
            app,
            org,
            $"""
             update public.job_lease l
                set heartbeat_at = now(), expires_at = least(now() + interval '60 seconds', j.execution_timeout_at)
               from public.job j
              where l.org_id = '{org:D}' and l.id = '{lease:D}' and l.outcome = 'active'
                and j.org_id = l.org_id and j.id = l.job_id
             """);

    private Task<DateTime> HeartbeatAtAsync(string database, Guid lease) =>
        fixture.ScalarAsync<DateTime>(database, $"select heartbeat_at from public.job_lease where id = '{lease:D}'");

    private Task<string> LeaseRowAsync(string database, Guid lease) =>
        fixture.ScalarAsync<string>(
            database, $"select row_to_json(l)::text from public.job_lease l where l.id = '{lease:D}'");
}
