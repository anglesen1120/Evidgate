using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Usage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The AI credit reserve reaper against a real PostgreSQL: a hold whose call never settled is refunded once, fresh or
/// already-settled holds are left alone, several tenants are swept in one fire, and a late consume racing the reaper
/// leaves exactly one settlement with a reserve still in flight. The database keeps every account equal to its fold.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCreditReaperTests
{
    private const long Grant = 1_000;
    private const long FirstHold = 400;
    private const long SecondHold = 200;
    private const long Consumed = 100;

    private readonly PostgresTenancyFixture _fixture;

    public AiCreditReaperTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reaper_RefundsStaleReserve_Once()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project) = await SeedTenantAsync(dedicated.Name);
        await GrantAsync(world, org, project, Grant);
        var call = await ReserveAsync(world, org, project, FirstHold);
        await BackdateReserveAsync(dedicated.Name, org, call);

        await RunReaperAsync(world);

        (await SettlementsAsync(dedicated.Name, org, call)).ShouldBe(["refund"]);
        (await AccountAsync(dedicated.Name, org)).ShouldBe("1000|0");
        (await FoldAsync(dedicated.Name, org)).ShouldBe("1000|0");
        (await CountAsync(dedicated.Name, $"select count(*) from public.ai_credit_entry where org_id = '{org:D}'")).ShouldBe(3L);
        (await CountAsync(dedicated.Name, $"select count(*) from public.usage_ledger_entry where org_id = '{org:D}' and metric = 'ai_credit'"))
            .ShouldBe(3L, "one usage ledger row per entry");
        var refund = await _fixture.ScalarAsync<string>(
            dedicated.Name,
            $"select billing_key || '|' || unit || '|' || quantity::text || '|' || project_id::text from public.usage_ledger_entry where org_id = '{org:D}' and billing_key = 'ai:{call:D}:refund'");
        refund.ShouldBe($"ai:{call:D}:refund|micro_credit_refund|400|{project:D}");

        // A second fire sees no open hold for the call: the refund is not repeated.
        await RunReaperAsync(world);

        (await SettlementsAsync(dedicated.Name, org, call)).ShouldBe(["refund"]);
        (await AccountAsync(dedicated.Name, org)).ShouldBe("1000|0");
        (await CountAsync(dedicated.Name, $"select count(*) from public.ai_credit_entry where org_id = '{org:D}'")).ShouldBe(3L);
    }

    [Fact]
    public async Task Reaper_LeavesFreshReserve_Untouched()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project) = await SeedTenantAsync(dedicated.Name);
        await GrantAsync(world, org, project, Grant);
        var call = await ReserveAsync(world, org, project, FirstHold);

        await RunReaperAsync(world);

        (await SettlementsAsync(dedicated.Name, org, call)).ShouldBeEmpty("the call is still within its whole gateway budget");
        (await AccountAsync(dedicated.Name, org)).ShouldBe("600|400");
        (await FoldAsync(dedicated.Name, org)).ShouldBe("600|400");
        (await CountAsync(dedicated.Name, $"select count(*) from public.ai_credit_entry where org_id = '{org:D}'")).ShouldBe(2L);
    }

    [Fact]
    public async Task Reaper_LeavesSettledReserve_Untouched()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project) = await SeedTenantAsync(dedicated.Name);
        await GrantAsync(world, org, project, Grant);
        var call = await ReserveAsync(world, org, project, FirstHold);
        await SeedCallAsync(dedicated.Name, org, project, call);
        (await SettleAsync(world, org, project, call, FirstHold, Consumed)).ShouldBeTrue();
        await BackdateReserveAsync(dedicated.Name, org, call, openRows: 0);

        await RunReaperAsync(world);

        (await SettlementsAsync(dedicated.Name, org, call)).ShouldBe(["consume"], "a settled reserve is never refunded");
        (await AccountAsync(dedicated.Name, org)).ShouldBe("900|0");
        (await FoldAsync(dedicated.Name, org)).ShouldBe("900|0");
        (await CountAsync(dedicated.Name, $"select count(*) from public.ai_credit_entry where org_id = '{org:D}'")).ShouldBe(3L);
    }

    /// <summary>No generated row can seed the trigger-written open hold, so its tenant policy is asserted by name.</summary>
    [Fact]
    public async Task OpenReserve_IsVisibleOnlyToItsOwnOrg()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (orgA, projectA) = await SeedTenantAsync(dedicated.Name);
        var (orgB, projectB) = await SeedTenantAsync(dedicated.Name);
        await GrantAsync(world, orgA, projectA, Grant);
        await GrantAsync(world, orgB, projectB, Grant);
        await ReserveAsync(world, orgA, projectA, FirstHold);
        await ReserveAsync(world, orgB, projectB, FirstHold);

        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(dedicated.Name), orgA);
        var visible = await scope.ScalarAsync<string>(
            "select string_agg(org_id::text, ',') from public.ai_credit_open_reserve");

        visible.ShouldBe(orgA.ToString("D"));
    }

    [Fact]
    public async Task Reaper_RefundsStaleReserves_OfTwoTenants()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (orgA, projectA) = await SeedTenantAsync(dedicated.Name);
        var (orgB, projectB) = await SeedTenantAsync(dedicated.Name);
        await GrantAsync(world, orgA, projectA, Grant);
        await GrantAsync(world, orgB, projectB, 2_000);
        var callA = await ReserveAsync(world, orgA, projectA, FirstHold);
        var callB = await ReserveAsync(world, orgB, projectB, 700);
        await BackdateReserveAsync(dedicated.Name, orgA, callA);
        await BackdateReserveAsync(dedicated.Name, orgB, callB);

        await RunReaperAsync(world);

        (await SettlementsAsync(dedicated.Name, orgA, callA)).ShouldBe(["refund"]);
        (await SettlementsAsync(dedicated.Name, orgB, callB)).ShouldBe(["refund"]);
        (await AccountAsync(dedicated.Name, orgA)).ShouldBe("1000|0");
        (await AccountAsync(dedicated.Name, orgB)).ShouldBe("2000|0");
        (await FoldAsync(dedicated.Name, orgA)).ShouldBe("1000|0");
        (await FoldAsync(dedicated.Name, orgB)).ShouldBe("2000|0");
    }

    [Fact]
    public async Task StaleReservesFunction_AppRoleCannotExecute_WorkerSchedCan()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project) = await SeedTenantAsync(dedicated.Name);
        await GrantAsync(world, org, project, 100);
        var call = await ReserveAsync(world, org, project, 40);
        await BackdateReserveAsync(dedicated.Name, org, call);

        await using (var app = new NpgsqlConnection(_fixture.AppConnectionString(dedicated.Name)))
        {
            await app.OpenAsync(Token);
            await using var command = new NpgsqlCommand(
                "select count(*) from evidgate.stale_ai_credit_reserves(now(), 10)", app);
            var refusal = await Should.ThrowAsync<PostgresException>(() => command.ExecuteScalarAsync(Token));
            refusal.SqlState.ShouldBe("42501");
        }

        await using var owner = await _fixture.OpenSuperuserAsync(dedicated.Name);
        await using (var setRole = new NpgsqlCommand("set role evidgate_worker_sched", owner))
        {
            await setRole.ExecuteNonQueryAsync(Token);
        }

        await using var allowed = new NpgsqlCommand(
            "select org_id, project_id, call_id, amount_micro from evidgate.stale_ai_credit_reserves(now(), 10)", owner);
        await using var reader = await allowed.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue("the sweep role may execute the function and sees the stale hold");
        (reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetInt64(3)).ShouldBe((org, project, call, 40L));
        (await reader.ReadAsync(Token)).ShouldBeFalse("only the one stale hold is listed");
    }

    [Fact]
    public async Task LateSettle_RacingReaper_LeavesOneSettlement_AndTheSecondReserveInFlight()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project, first, second) = await SeedRaceAsync(dedicated.Name, world);

        var reaper = RunReaperAsync(world);
        var lateSettle = SettleAsync(world, org, project, first, FirstHold, Consumed);
        await Task.WhenAll(reaper, lateSettle);

        var won = await lateSettle;
        var settlements = await SettlementsAsync(dedicated.Name, org, first);
        settlements.Count.ShouldBe(1, "a consume and a refund can never both settle one reserve");
        settlements[0].ShouldBe(won ? "consume" : "refund", "the late settle reports true only when its consume landed");
        await AssertSecondReserveInFlightAsync(dedicated.Name, org, second);
    }

    [Fact]
    public async Task Reaper_ThenLateSettle_RefundsOnce_AndTheLateConsumeIsRefused()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project, first, second) = await SeedRaceAsync(dedicated.Name, world);

        await RunReaperAsync(world);
        var late = await SettleAsync(world, org, project, first, FirstHold, Consumed);

        late.ShouldBeFalse("the reserve was already refunded by the reaper");
        (await SettlementsAsync(dedicated.Name, org, first)).ShouldBe(["refund"]);
        (await AccountAsync(dedicated.Name, org)).ShouldBe("800|200");
        (await FoldAsync(dedicated.Name, org)).ShouldBe("800|200");
        await AssertSecondReserveInFlightAsync(dedicated.Name, org, second);
    }

    [Fact]
    public async Task LateSettle_ThenReaper_ConsumesOnce_AndReaperWritesNothing()
    {
        await using var dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = StartWorld(dedicated.Name);
        var (org, project, first, second) = await SeedRaceAsync(dedicated.Name, world);

        (await SettleAsync(world, org, project, first, FirstHold, Consumed)).ShouldBeTrue();
        await RunReaperAsync(world);

        (await SettlementsAsync(dedicated.Name, org, first)).ShouldBe(["consume"], "the settled reserve is no longer stale");
        (await AccountAsync(dedicated.Name, org)).ShouldBe("700|200");
        (await FoldAsync(dedicated.Name, org)).ShouldBe("700|200");
        await AssertSecondReserveInFlightAsync(dedicated.Name, org, second);
    }

    /// <summary>One grant and two reserves, the first stale and with its call row; the second stays fresh and in flight.</summary>
    private async Task<(Guid Org, Guid Project, Guid First, Guid Second)> SeedRaceAsync(string database, World world)
    {
        var (org, project) = await SeedTenantAsync(database);
        await GrantAsync(world, org, project, Grant);
        var first = await ReserveAsync(world, org, project, FirstHold);
        var second = await ReserveAsync(world, org, project, SecondHold);
        await SeedCallAsync(database, org, project, first);
        await BackdateReserveAsync(database, org, first);
        return (org, project, first, second);
    }

    private async Task AssertSecondReserveInFlightAsync(string database, Guid org, Guid second)
    {
        (await _fixture.ColumnAsync<string>(
            database,
            $"select kind from public.ai_credit_entry where org_id = '{org:D}' and call_id = '{second:D}'"))
            .ShouldBe(["reserve"], "a fresh reserve in flight is never touched by the reaper or the other call's settle");
        var account = await AccountAsync(database, org);
        account.ShouldEndWith($"|{SecondHold}");
        (await FoldAsync(database, org)).ShouldBe(account);
    }

    private World StartWorld(string database)
    {
        var app = NpgsqlDataSource.Create(_fixture.AppConnectionString(database));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(app);
        services.AddSingleton<IWorkerSchedDataSource>(new SweepRoleSource(_fixture, database));
        services.AddSingleton<IRequestPrincipalAccessor, RequestPrincipalAccessor>();
        services.AddEvidgateTenancy();
        services.AddUsageModule();
        services.AddHealingModule(
            HealingLlmTestConfiguration.Build(HealingProviderSelection.Mock),
            HealingLlmTestConfiguration.Host(Environments.Development));

        return new World(app, services.BuildServiceProvider());
    }

    private async Task<(Guid Org, Guid Project)> SeedTenantAsync(string database)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var slug = Unique.Slug("credit-reaper");
        await _fixture.ExecuteAsync(
            database,
            $"""
            insert into public.organization (id, name, slug) values ('{org:D}', '{slug}', '{slug}');
            insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'pp', '{slug}');
            """);

        return (org, project);
    }

    private Task SeedCallAsync(string database, Guid org, Guid project, Guid callId) =>
        _fixture.ExecuteAsync(
            database,
            $"""
            insert into public.healing_llm_call (id, org_id, project_id, purpose, model, prompt_version, status)
            values ('{callId:D}', '{org:D}', '{project:D}', 'authoring_generation', 'test-model', 'v1', 'ok');
            """);

    /// <summary>Moves a reserve's creation time an hour back; the append-only trigger refuses UPDATE, so replica mode skips it.</summary>
    private async Task BackdateReserveAsync(string database, Guid org, Guid callId, int openRows = 1)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(database);
        await using var transaction = await connection.BeginTransactionAsync(Token);
        await using (var mode = new NpgsqlCommand("set local session_replication_role = replica", connection, transaction))
        {
            await mode.ExecuteNonQueryAsync(Token);
        }

        await using (var update = new NpgsqlCommand(
            $"""
            update public.ai_credit_entry
               set created_at = now() - interval '1 hour'
             where org_id = '{org:D}' and call_id = '{callId:D}' and kind = 'reserve'
            """,
            connection,
            transaction))
        {
            (await update.ExecuteNonQueryAsync(Token)).ShouldBe(1, "the reserve under test was backdated");
        }

        await using (var open = new NpgsqlCommand(
            $"""
            update public.ai_credit_open_reserve
               set reserved_at = now() - interval '1 hour'
             where org_id = '{org:D}' and call_id = '{callId:D}'
            """,
            connection,
            transaction))
        {
            (await open.ExecuteNonQueryAsync(Token)).ShouldBe(openRows, "the open reserve under test was backdated");
        }

        await transaction.CommitAsync(Token);
    }

    private static async Task GrantAsync(World world, Guid org, Guid project, long amount)
    {
        var result = await InTenantAsync(world, org, project, (provider, ct) =>
            provider.GetRequiredService<AiCreditWriter>()
                .AppendAsync(
                    org,
                    new CreditEntryRequest(CreditEntryKind.Grant, amount, null, Guid.NewGuid().ToString("N"), null),
                    ct)
                .AsTask());
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
    }

    private static async Task<Guid> ReserveAsync(World world, Guid org, Guid project, long amount)
    {
        var call = Guid.CreateVersion7();
        var result = await InTenantAsync(world, org, project, (provider, ct) =>
            provider.GetRequiredService<IAiCreditMeter>().ReserveAsync(org, project, call, amount, ct).AsTask());
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        return call;
    }

    private static Task<bool> SettleAsync(
        World world,
        Guid org,
        Guid project,
        Guid callId,
        long reservedMicro,
        long consumedMicro) =>
        InTenantAsync(world, org, project, (provider, ct) =>
            provider.GetRequiredService<IAiCreditMeter>()
                .SettleAsync(org, callId, reservedMicro, consumedMicro, consumedMicro, ct).AsTask());

    private static async Task RunReaperAsync(World world)
    {
        var handler = world.Provider.GetRequiredService<AiCreditReserveReaperTaskHandler>();
        await handler.HandleAsync(new AiCreditReserveReaperPayload(), null, Token).ConfigureAwait(false);
    }

    private static async Task<T> InTenantAsync<T>(
        World world,
        Guid org,
        Guid project,
        Func<IServiceProvider, CancellationToken, Task<T>> work)
    {
        var token = Token;
        await using var services = world.Provider.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(org, project, false, token).ConfigureAwait(false);
        var result = await work(provider, token).ConfigureAwait(false);
        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    private async Task<IReadOnlyList<string>> SettlementsAsync(string database, Guid org, Guid callId) =>
        await _fixture.ColumnAsync<string>(
            database,
            $"select kind from public.ai_credit_entry where org_id = '{org:D}' and call_id = '{callId:D}' and kind in ('consume', 'refund')");

    private async Task<string> AccountAsync(string database, Guid org)
    {
        var account = await _fixture.ScalarAsync<string>(
            database,
            $"select balance_micro::text || '|' || reserved_micro::text from public.ai_credit_account where org_id = '{org:D}'");
        account.ShouldNotBeNull();
        return account;
    }

    private async Task<string> FoldAsync(string database, Guid org)
    {
        var fold = await _fixture.ScalarAsync<string>(
            database,
            $"""
            select coalesce(sum(case kind
                     when 'grant' then amount_micro
                     when 'adjust' then amount_micro
                     when 'refund' then amount_micro
                     when 'reserve' then -amount_micro
                     when 'expire' then -amount_micro
                     when 'consume' then released_micro - amount_micro
                   end), 0)::text
                || '|' ||
                   coalesce(sum(case kind
                     when 'reserve' then amount_micro
                     when 'refund' then -released_micro
                     when 'consume' then -released_micro
                     else 0
                   end), 0)::text
              from public.ai_credit_entry
             where org_id = '{org:D}'
            """);
        fold.ShouldNotBeNull();
        return fold;
    }

    private Task<long> CountAsync(string database, string sql) => _fixture.ScalarAsync<long>(database, sql);

    private sealed record World(NpgsqlDataSource App, ServiceProvider Provider) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            await App.DisposeAsync();
        }
    }

    /// <summary>Opens a superuser session switched to the sweep role, standing in for the worker's sweep DSN.</summary>
    private sealed class SweepRoleSource(PostgresTenancyFixture fixture, string database) : IWorkerSchedDataSource
    {
        public async ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken = default)
        {
            var connection = await fixture.OpenSuperuserAsync(database).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("set role evidgate_worker_sched", connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
    }
}
