using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The job_lease guards: the insert outcome, the ended lease, the holder, and one active lease per job.</summary>
public sealed partial class JobSchemaTests
{
    [Fact]
    public async Task LeaseTrigger_RefusesAnInsertThatIsNotActive_AppRoleByGrant_OwnerByGuard()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await world.SeedJobAsync(pool);
        var sql =
            $"""
             insert into public.job_lease
                 (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at, outcome)
             values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{job:D}', '{agent.IdentityId:D}', 1, now(), now(),
                     now() + interval '90 seconds', 'expired')
             """;

        await AssertRefusalsAsync(world,
        [
            Split(world, "lease inserted expired", sql,
                new Expected("42501", "permission denied"), new Expected("23514", "job_lease_state_invalid")),
        ]);
    }

    [Fact]
    public async Task LeaseTrigger_RefusesChangingAnEndedLease_ForBothRoles()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await SeedJobInStateAsync(world, pool, "leased");
        var lease = await AddLeaseAsync(world, job, agent.IdentityId, epoch: 1, ended: true);
        var final = new Expected("23514", "job_lease_final");
        var cases = new List<RefusalCase>
        {
            Both(world, "ended lease heartbeat", $"update public.job_lease set heartbeat_at = now() where id = '{lease:D}'",
                final),
            Both(world, "ended lease outcome",
                $"update public.job_lease set outcome = 'completed' where id = '{lease:D}'", final),
            Both(world, "ended lease expiry", $"update public.job_lease set expires_at = now() where id = '{lease:D}'",
                final),
        };

        await AssertRefusalsAsync(world, cases);
    }

    [Fact]
    public async Task LeaseTrigger_RefusesChangingTheHolder_OwnerByGuard_AppRoleByGrant()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var other = await world.SeedAgentAsync(pool);
        var job = await SeedJobInStateAsync(world, pool, "leased");
        var lease = await AddLeaseAsync(world, job, agent.IdentityId, epoch: 1, ended: false);
        var sql = $"update public.job_lease set service_identity_id = '{other.IdentityId:D}' where id = '{lease:D}'";

        await AssertRefusalsAsync(world,
        [
            Split(world, "lease holder changed", sql,
                new Expected("42501", "permission denied"), new Expected("23514", "job_lease_immutable")),
        ]);
    }

    [Fact]
    public async Task Lease_SecondActiveLease_IsRefusedByTheActiveKey_ForBothRoles()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var job = await SeedJobInStateAsync(world, pool, "leased");
        await AddLeaseAsync(world, job, agent.IdentityId, epoch: 1, ended: false);
        var second = Guid.CreateVersion7();
        var sql =
            $"""
             insert into public.job_lease
                 (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
             values ('{second:D}', '{world.Org:D}', '{job:D}', '{agent.IdentityId:D}', 2, now(), now(),
                     now() + interval '90 seconds')
             """;

        await AssertRefusalsAsync(world,
        [
            Both(world, "second active lease", sql, new Expected("23505", Constraint: "job_lease_active_key")),
        ]);
    }
}
