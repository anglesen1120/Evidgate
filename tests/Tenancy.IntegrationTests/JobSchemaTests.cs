using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The database guards of a job and its leases, through the app role in a tenant transaction and through the owner
/// where the app role's column grants stop it first: each refusal is pinned by its SQLSTATE and its raise prefix or
/// constraint, so a removed trigger or grant fails the case.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class JobSchemaTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    private readonly TenancyHostPool _hosts = hosts;

    private Task<JobLeaseWorld> StartAsync() => JobLeaseWorld.StartAsync(_fixture, _hosts);

    [Fact]
    public async Task JobTrigger_RefusesIllegalStateAndEpochChanges_ForBothRoles()
    {
        await using var world = await StartAsync();
        var f = await SeedFixturesAsync(world);
        var invalid = new Expected("23514", "job_state_invalid");
        var final = new Expected("23514", "job_final");
        var epoch = new Expected("23514", "job_epoch_invalid");
        var cases = new List<RefusalCase>
        {
            Both(world, "finished job", $"update public.job set state = 'queued' where id = '{f.Finished}'", final),
            Both(world, "lost job", $"update public.job set state = 'queued' where id = '{f.Lost}'", final),
            Both(world, "canceled job", $"update public.job set state = 'queued' where id = '{f.Canceled}'", final),
            Both(world, "unschedulable job", $"update public.job set state = 'queued' where id = '{f.Unschedulable}'", final),
            Both(world, "queued to running", $"update public.job set state = 'running' where id = '{f.Queued}'", invalid),
            Both(world, "queued to finished", $"update public.job set state = 'finished' where id = '{f.Queued}'", invalid),
            Both(world, "queued to lost", $"update public.job set state = 'lost' where id = '{f.Queued}'", invalid),
            Both(world, "side-effecting leased to queued",
                $"update public.job set state = 'queued' where id = '{f.SideEffectLeased}'", invalid),
            Both(world, "side-effecting running to queued",
                $"update public.job set state = 'queued' where id = '{f.SideEffectRunning}'", invalid),
            Both(world, "running to leased", $"update public.job set state = 'leased' where id = '{f.Running}'", invalid),
            Both(world, "running to unschedulable",
                $"update public.job set state = 'unschedulable' where id = '{f.Running}'", invalid),
            Both(world, "leased to unschedulable",
                $"update public.job set state = 'unschedulable' where id = '{f.Leased}'", invalid),
            Both(world, "claim raising the epoch by two",
                $"update public.job set state = 'leased', epoch = 2 where id = '{f.Queued}'", epoch),
            Both(world, "leased to running with a new epoch",
                $"update public.job set state = 'running', epoch = 2 where id = '{f.Leased}'", epoch),
            Both(world, "cancel raising the epoch",
                $"update public.job set state = 'canceled', epoch = 1 where id = '{f.Queued}'", epoch),
            Both(world, "deadline moved without a claim",
                $"update public.job set state = 'running', execution_timeout_at = now() + interval '10 minutes' "
                + $"where id = '{f.Leased}'", epoch),
        };

        await AssertRefusalsAsync(world, cases);
    }

    [Fact]
    public async Task JobTrigger_RefusesIdentityChanges_OwnerByGuard_AppRoleByGrant()
    {
        await using var world = await StartAsync();
        var f = await SeedFixturesAsync(world);
        var denied = new Expected("42501", "permission denied");
        var immutable = new Expected("23514", "job_immutable");
        var cases = new List<RefusalCase>
        {
            Split(world, "pool_id changed", $"update public.job set pool_id = '{f.OtherPool}' where id = '{f.Leased}'",
                denied, immutable),
            Split(world, "job_spec_hash changed",
                $"update public.job set job_spec_hash = 'sha256:{new string('b', 64)}' where id = '{f.Leased}'",
                denied, immutable),
            Split(world, "run_id changed", $"update public.job set run_id = '{f.OtherRun}' where id = '{f.Leased}'",
                denied, immutable),
        };

        await AssertRefusalsAsync(world, cases);
    }

    [Fact]
    public async Task JobTrigger_RefusesInvalidInserts_OwnerByGuard_AppRoleByGrant()
    {
        await using var world = await StartAsync();
        var f = await SeedFixturesAsync(world);
        var denied = new Expected("42501", "permission denied");
        var invalid = new Expected("23514", "job_state_invalid");
        var cases = new List<RefusalCase>
        {
            Split(world, "insert not queued",
                InsertJobSql(world.Org, f.Pool, f.Run, Guid.CreateVersion7(), 900001, "state", "'leased'"),
                denied, invalid),
            Split(world, "insert with epoch one",
                InsertJobSql(world.Org, f.Pool, f.Run, Guid.CreateVersion7(), 900002, "epoch", "1"),
                denied, invalid),
        };

        await AssertRefusalsAsync(world, cases);
    }

    [Fact]
    public async Task JobSchema_AppRole_PermitsTheAllowedJobAndLeaseWrites()
    {
        await using var world = await StartAsync();
        var pool = await world.SeedPoolAsync();
        var agent = await world.SeedAgentAsync(pool);
        var run = await world.SeedRunAsync();
        var job = Guid.CreateVersion7();
        var lease = Guid.CreateVersion7();
        await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org);

        await app.ExecuteAsync(InsertJobSql(world.Org, pool, run, job, 700001, "", ""));
        await app.ExecuteAsync($"update public.job set state = 'leased', epoch = 1 where id = '{job:D}'");
        await app.ExecuteAsync(
            $"""
             insert into public.job_lease
                 (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
             values ('{lease:D}', '{world.Org:D}', '{job:D}', '{agent.IdentityId:D}', 1, now(), now(),
                     now() + interval '90 seconds')
             """);
        await app.ExecuteAsync($"update public.job_lease set outcome = 'completed' where id = '{lease:D}'");
        await app.ExecuteAsync($"update public.job set state = 'finished' where id = '{job:D}'");
        await app.CommitAsync();

        (await world.JobAsync(job)).State.ShouldBe("finished");
        (await world.LeasesAsync(job)).ShouldHaveSingleItem().Outcome.ShouldBe("completed");
    }

    private static RefusalCase Both(JobLeaseWorld world, string name, string sql, Expected expected) =>
        new(world.Org, name, sql, expected, expected);

    private static RefusalCase Split(JobLeaseWorld world, string name, string sql, Expected app, Expected owner) =>
        new(world.Org, name, sql, app, owner);

    private static string InsertJobSql(
        Guid org, Guid pool, Guid run, Guid id, int shard, string extraColumns, string extraValues)
    {
        const string Columns =
            "id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting, run_namespace";
        var values = $"'{id:D}', '{org:D}', '{run:D}', 'shard-{shard}', '{pool:D}', "
            + $"jsonb_build_object(), 'sha256:{new string('d', 64)}', false, 'ns-schema'";

        return extraColumns.Length > 0
            ? $"insert into public.job ({Columns}, {extraColumns}) values ({values}, {extraValues})"
            : $"insert into public.job ({Columns}) values ({values})";
    }

    private async Task AssertRefusalsAsync(JobLeaseWorld world, List<RefusalCase> cases)
    {
        foreach (var item in cases)
        {
            await AssertRefusedAsync(world, item.Org, item.Sql, item.App, "app", item.Name);
            await AssertRefusedAsync(world, item.Org, item.Sql, item.Owner, "owner", item.Name);
        }
    }

    private async Task AssertRefusedAsync(
        JobLeaseWorld world, Guid org, string sql, Expected expected, string role, string name)
    {
        PostgresException error;
        if (role == "app")
        {
            await using var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), org);
            error = await app.CaptureErrorAsync(sql);
        }
        else
        {
            await using var owner = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), org);
            error = await owner.CaptureErrorAsync(sql);
        }

        error.SqlState.ShouldBe(expected.SqlState, $"{name} ({role}): {error.MessageText}");
        if (expected.MessagePrefix is { } prefix)
        {
            error.MessageText.ShouldStartWith(prefix, Case.Sensitive, $"{name} ({role}): {error.MessageText}");
        }

        if (expected.Constraint is { } constraint)
        {
            error.ConstraintName.ShouldBe(constraint, $"{name} ({role}): {error.MessageText}");
        }
    }

    private static async Task<SchemaFixtures> SeedFixturesAsync(JobLeaseWorld world)
    {
        var pool = await world.SeedPoolAsync();
        var otherPool = await world.SeedPoolAsync();
        var run = await world.SeedRunAsync();
        var otherRun = await world.SeedRunAsync();

        return new SchemaFixtures(
            pool,
            otherPool,
            run,
            otherRun,
            await SeedJobInStateAsync(world, pool, "queued"),
            await SeedJobInStateAsync(world, pool, "canceled"),
            await SeedJobInStateAsync(world, pool, "unschedulable"),
            await SeedJobInStateAsync(world, pool, "leased"),
            await SeedJobInStateAsync(world, pool, "finished"),
            await SeedJobInStateAsync(world, pool, "lost"),
            await SeedJobInStateAsync(world, pool, "leased", sideEffecting: true),
            await SeedJobInStateAsync(world, pool, "running"),
            await SeedJobInStateAsync(world, pool, "running", sideEffecting: true));
    }

    private static async Task<Guid> SeedJobInStateAsync(
        JobLeaseWorld world, Guid pool, string state, bool sideEffecting = false)
    {
        var job = await world.SeedJobAsync(pool, sideEffecting);
        if (state == "queued")
        {
            return job;
        }

        if (state is "canceled" or "unschedulable")
        {
            await world.ExecuteAsync($"update public.job set state = '{state}' where id = '{job:D}'");
            return job;
        }

        await world.ExecuteAsync($"update public.job set state = 'leased', epoch = 1 where id = '{job:D}'");
        if (state != "leased")
        {
            await world.ExecuteAsync($"update public.job set state = '{state}' where id = '{job:D}'");
        }

        return job;
    }

    private static async Task<Guid> AddLeaseAsync(
        JobLeaseWorld world, Guid job, Guid identity, int epoch, bool ended)
    {
        var id = Guid.CreateVersion7();
        await world.ExecuteAsync(
            $"""
             insert into public.job_lease
                 (id, org_id, job_id, service_identity_id, epoch, leased_at, heartbeat_at, expires_at)
             values ('{id:D}', '{world.Org:D}', '{job:D}', '{identity:D}', {epoch}, now(), now(),
                     now() + interval '90 seconds')
             """);
        if (ended)
        {
            await world.ExecuteAsync($"update public.job_lease set outcome = 'expired' where id = '{id:D}'");
        }

        return id;
    }

    private sealed record Expected(string SqlState, string? MessagePrefix = null, string? Constraint = null);

    private sealed record RefusalCase(Guid Org, string Name, string Sql, Expected App, Expected Owner);

    private sealed record SchemaFixtures(
        Guid Pool,
        Guid OtherPool,
        Guid Run,
        Guid OtherRun,
        Guid Queued,
        Guid Canceled,
        Guid Unschedulable,
        Guid Leased,
        Guid Finished,
        Guid Lost,
        Guid SideEffectLeased,
        Guid Running,
        Guid SideEffectRunning);
}
