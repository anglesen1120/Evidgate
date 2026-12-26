using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingLlmOptInGateTests
{
    private async Task<World> StartAsync(
        Action<IServiceCollection>? configure = null,
        string provider = HealingProviderSelection.Mock,
        string? environment = null,
        string? baseAddress = null,
        string? apiKeySecret = null,
        long? creditMicro = HealingLlmCreditTestSupport.DefaultGrantMicro)
    {
        var database = await _fixture.SharedDatabaseAsync();
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();

        await using (var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database)))
        {
            var orgSlug = Unique.Slug("healing-optin");
            var projectSlug = Unique.Slug("checkout");
            await seed.ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
                ("id", org),
                ("name", orgSlug),
                ("slug", orgSlug));
            await seed.ExecuteAsync(
                "insert into public.project (id, org_id, name, slug) values (@id, @org_id, @name, @slug)",
                ("id", project),
                ("org_id", org),
                ("name", projectSlug),
                ("slug", projectSlug));
            await seed.CommitAsync();
        }

        var dataSource = NpgsqlDataSource.Create(_fixture.AppConnectionString(database));
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddEvidgateTenancy();
        services.AddHealingCreditSupport();
        services.AddHealingModule(
            HealingLlmTestConfiguration.Build(provider, baseAddress, apiKeySecret),
            HealingLlmTestConfiguration.Host(environment ?? Environments.Development));
        services.Replace(ServiceDescriptor.Singleton(HealingLlmTestSeams.ReadableKey()));
        configure?.Invoke(services);

        var built = services.BuildServiceProvider();
        if (creditMicro is { } amount)
        {
            await HealingLlmCreditTestSupport.GrantAsync(built, org, project, amount);
        }

        return new World(org, project, _fixture.OwnerConnectionString(database), dataSource, built);
    }

    private static async Task<Result<HealingLlmInvocation>> InvokeRawAsync(
        World world,
        HealingLlmRequest request,
        CancellationToken cancellationToken)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<HealingLlmGateway>();
        return await gateway.InvokeAsync(world.Org, request, cancellationToken);
    }

    private static async Task<HealingLlmInvocation> InvokeAsync(World world, HealingLlmRequest request)
    {
        var result = await InvokeRawAsync(world, request, TestContext.Current.CancellationToken);
        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        return result.Value!;
    }

    private static async Task SeedBudgetAsync(World world, decimal capCost, int capTokens)
    {
        await using var seed = await TenantScope.BeginAsync(world.OwnerConnectionString);
        await seed.ExecuteAsync(
            """
            insert into public.healing_llm_budget
                (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens, used_cost, used_tokens)
            values
                (@id, @org_id, @project_id, 'daily', (now() at time zone 'utc')::date, @cap_cost, @cap_tokens, 0, 0)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", world.Org),
            ("project_id", world.Project),
            ("cap_cost", capCost),
            ("cap_tokens", capTokens));
        await seed.CommitAsync();
    }

    private static async Task<Guid> SeedOptInAsync(
        World world,
        string state,
        string scope,
        string provider = Provider)
    {
        var id = Guid.CreateVersion7();
        var now = DateTime.UtcNow;
        var approvedBy = state is HealingOptInStates.Active or HealingOptInStates.Revoked ? (Guid?)Guid.NewGuid() : null;
        var approvedAt = approvedBy is null ? (DateTime?)null : now;
        var closedBy = state == HealingOptInStates.Rejected ? (Guid?)Guid.NewGuid() : null;
        var closedAt = state is HealingOptInStates.Rejected or HealingOptInStates.Expired ? (DateTime?)now : null;
        var closeReason = state == HealingOptInStates.Expired
            ? "request window passed"
            : state == HealingOptInStates.Rejected ? "rejected by a second admin" : null;
        var revokedBy = state == HealingOptInStates.Revoked ? (Guid?)Guid.NewGuid() : null;
        var revokedAt = revokedBy is null ? (DateTime?)null : now;

        await using var seed = await TenantScope.BeginAsync(world.OwnerConnectionString);
        await seed.ExecuteAsync(
            """
            insert into public.healing_optin
              (id, org_id, provider, state, scope, requested_by, requested_at, requested_expires_at,
               approved_by, approved_at, test_data_only_acknowledged,
               closed_by, closed_at, close_reason, revoked_by, revoked_at, revoke_reason)
            values
              (@id, @org_id, @provider, @state, @scope::jsonb, @requested_by, now() - interval '1 hour',
               now() + interval '30 days', @approved_by::uuid, @approved_at::timestamptz, @acknowledged,
               @closed_by::uuid, @closed_at::timestamptz, @close_reason::text,
               @revoked_by::uuid, @revoked_at::timestamptz, @revoke_reason::text)
            """,
            ("id", id),
            ("org_id", world.Org),
            ("provider", provider),
            ("state", state),
            ("scope", scope),
            ("requested_by", Guid.NewGuid()),
            ("approved_by", (object?)approvedBy ?? DBNull.Value),
            ("approved_at", (object?)approvedAt ?? DBNull.Value),
            ("acknowledged", approvedBy is not null),
            ("closed_by", (object?)closedBy ?? DBNull.Value),
            ("closed_at", (object?)closedAt ?? DBNull.Value),
            ("close_reason", (object?)closeReason ?? DBNull.Value),
            ("revoked_by", (object?)revokedBy ?? DBNull.Value),
            ("revoked_at", (object?)revokedAt ?? DBNull.Value),
            ("revoke_reason", revokedBy is null ? DBNull.Value : "revoked by the tenant"));
        await seed.CommitAsync();
        return id;
    }

    private static async Task RevokeAsync(World world, Guid optinId)
    {
        await using var seed = await TenantScope.BeginAsync(world.OwnerConnectionString);
        await seed.ExecuteAsync(
            """
            update public.healing_optin
               set state = 'revoked', revoked_by = @by, revoked_at = now(), revoke_reason = 'revoked by test'
             where org_id = @org_id and id = @id
            """,
            ("by", Guid.NewGuid()),
            ("org_id", world.Org),
            ("id", optinId));
        await seed.CommitAsync();
    }

    private static void RevokeSync(World world, Guid optinId)
    {
        using var connection = new NpgsqlConnection(world.OwnerConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(
            """
            update public.healing_optin
               set state = 'revoked', revoked_by = @by, revoked_at = now(), revoke_reason = 'revoked before the send'
             where org_id = @org_id and id = @id
            """,
            connection);
        _ = command.Parameters.AddWithValue("by", Guid.NewGuid());
        _ = command.Parameters.AddWithValue("org_id", world.Org);
        _ = command.Parameters.AddWithValue("id", optinId);
        command.ExecuteNonQuery();
    }

    private static async Task<IReadOnlyList<CallRow>> ReadCallsAsync(World world) =>
        await QueryAsync<CallRow>(
            world,
            """
            select id as "Id", status as "Status", tokens as "Tokens", cost as "Cost", attempt as "Attempt",
                   redaction_report_hash as "ReportHash", optin_id as "OptinId", request_hash as "RequestHash"
              from public.healing_llm_call
             order by created_at, id
            """);

    private static async Task<IReadOnlyList<EvidenceRow>> ReadEvidenceAsync(World world) =>
        await QueryAsync<EvidenceRow>(
            world,
            """
            select call_id as "CallId", project_id as "ProjectId", provider as "Provider", optin_id as "OptinId",
                   redaction_report_hash as "ReportHash", cardinality(data_categories) as "CategoryCount",
                   data_categories[1] as "Category"
              from public.cross_border_transfer_evidence
             order by created_at, id
            """);

    private static async Task<IReadOnlyList<OptInAuditRow>> ReadOptInAuditsAsync(World world) =>
        await QueryAsync<OptInAuditRow>(
            world,
            """
            select action as "Action", actor_type as "ActorType", actor_id as "ActorId", object_type as "ObjectType",
                   object_id as "ObjectId", project_id as "ProjectId", metadata::text as "Metadata"
              from public.audit_log
             where action = 'healing_llm.blocked_no_optin'
            """);

    private static async Task<CreditSnapshot> ReadCreditSnapshotAsync(World world)
    {
        var account = (await QueryAsync<CreditAccountRow>(
            world,
            """select balance_micro as "BalanceMicro", reserved_micro as "ReservedMicro" from public.ai_credit_account"""))
            .ShouldHaveSingleItem();
        var entries = await QueryAsync<CreditEntryRow>(
            world,
            """select kind as "Kind", amount_micro as "AmountMicro" from public.ai_credit_entry order by created_at, id""");
        var ledger = await QueryAsync<CreditLedgerRow>(
            world,
            """select unit as "Unit" from public.usage_ledger_entry where metric = 'ai_credit' order by created_at, id""");
        return new CreditSnapshot(account.BalanceMicro, account.ReservedMicro, entries, ledger);
    }

    private static async Task<(decimal Cost, int Tokens)> ReadBudgetUsedAsync(World world) =>
        (await ScalarAsync<decimal>(
            world,
            "select used_cost from public.healing_llm_budget where project_id = @project_id",
            new { project_id = world.Project }),
         await ScalarAsync<int>(
            world,
            "select used_tokens from public.healing_llm_budget where project_id = @project_id",
            new { project_id = world.Project }));

    private static async Task<IReadOnlyList<T>> QueryAsync<T>(World world, string sql)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(
            world.Org, world.Project, readOnlyTransaction: true, TestContext.Current.CancellationToken);
        return await services.ServiceProvider.GetRequiredService<ITenantDb>()
            .QueryAsync<T>(sql, null, TestContext.Current.CancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(World world, string sql, object? parameters = null)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(
            world.Org, world.Project, readOnlyTransaction: true, TestContext.Current.CancellationToken);
        return (await services.ServiceProvider.GetRequiredService<ITenantDb>()
            .ScalarAsync<T>(sql, parameters, TestContext.Current.CancellationToken))!;
    }

    private sealed record World(
        Guid Org,
        Guid Project,
        string OwnerConnectionString,
        NpgsqlDataSource DataSource,
        ServiceProvider Provider) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            await DataSource.DisposeAsync();
        }
    }

    private sealed record CallRow(
        Guid Id,
        string Status,
        int Tokens,
        decimal Cost,
        int Attempt,
        string? ReportHash,
        Guid? OptinId,
        string? RequestHash);

    private sealed record EvidenceRow(
        Guid CallId,
        Guid ProjectId,
        string Provider,
        Guid OptinId,
        string ReportHash,
        int CategoryCount,
        string Category);

    private sealed record OptInAuditRow(
        string Action,
        string ActorType,
        string ActorId,
        string ObjectType,
        string ObjectId,
        Guid ProjectId,
        string Metadata);

    private sealed record CreditAccountRow(long BalanceMicro, long ReservedMicro);

    private sealed record CreditEntryRow(string Kind, long AmountMicro);

    private sealed record CreditLedgerRow(string Unit);

    private sealed record CreditSnapshot(
        long BalanceMicro,
        long ReservedMicro,
        IReadOnlyList<CreditEntryRow> Entries,
        IReadOnlyList<CreditLedgerRow> Ledger);

    private sealed class SpyProvider(Func<HealingLlmRequest, HealingLlmResult>? answer = null) : IHealingLlmProvider
    {
        private readonly List<string> _payloads = [];
        private int _calls;

        internal int Calls => Volatile.Read(ref _calls);

        internal IReadOnlyList<string> Payloads
        {
            get
            {
                lock (_payloads)
                {
                    return [.. _payloads];
                }
            }
        }

        public Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = Interlocked.Increment(ref _calls);
            lock (_payloads)
            {
                _payloads.Add(request.Payload);
            }

            return Task.FromResult(
                (answer ?? (_ => new HealingLlmResult(HealingLlmStatuses.Ok, Answer, 12, 0.01m)))(request));
        }
    }

    private sealed class FaultingScopeFactory : ITenantScopeFactory
    {
        private int _target;
        private int _seen;
        private Func<Exception>? _throwFactory;
        private Action? _before;

        internal NpgsqlTenantScopeFactory? Inner { get; set; }

        public ITenantScope? Current => Inner?.Current;

        public ITenantScope Require() => Inner!.Require();

        internal void Arm(int call, Func<Exception> throwFactory)
        {
            _seen = 0;
            _target = call;
            _throwFactory = throwFactory;
        }

        /// <summary>Runs <paramref name="action"/> once, before the <paramref name="call"/>th transaction opens.</summary>
        internal void Before(int call, Action action)
        {
            _seen = 0;
            _target = call;
            _before = action;
        }

        public Task<ITenantScope> BeginAsync(
            Guid orgId,
            Guid? projectId = null,
            bool readOnlyTransaction = false,
            CancellationToken cancellationToken = default)
        {
            if (_target > 0 && Interlocked.Increment(ref _seen) == _target)
            {
                _target = 0;
                if (_before is { } action)
                {
                    _before = null;
                    action();
                    return Inner!.BeginAsync(orgId, projectId, readOnlyTransaction, cancellationToken);
                }

                var fail = _throwFactory!;
                _throwFactory = null;
                return Task.FromException<ITenantScope>(fail());
            }

            return Inner!.BeginAsync(orgId, projectId, readOnlyTransaction, cancellationToken);
        }
    }
}
