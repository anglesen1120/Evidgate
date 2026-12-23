using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One dedicated database, one tenant (plus more on demand) and the module's real composition for the AI spend cases:
/// the platform counter is database-wide, so each world owns its database and every tenant gets its own project,
/// consent, credit grant and daily budget row.
/// </summary>
internal sealed partial class AiSpendTestWorld : IAsyncDisposable
{
    /// <summary>The hold one call takes: two attempts at the per-call estimate of 0.001 credit.</summary>
    internal const long DefaultHoldMicro = 2_000;

    internal const long DefaultGrantMicro = 1_000_000;
    internal const string Payload = "Design the checkout checklist for the shop.";
    internal const string Answer = """{"checklist":["open the cart"]}""";
    internal const string ChecklistSchema = """
        {"$schema":"https://json-schema.org/draft/2020-12/schema","type":"object","required":["checklist"],
         "properties":{"checklist":{"type":"array","items":{"type":"string"}}},"additionalProperties":false}
        """;

    private const string Model = "healing-test-model";
    private const string PromptVersion = "v1";

    private AiSpendTestWorld(
        PostgresTenancyFixture fixture,
        DedicatedDatabase database,
        NpgsqlDataSource dataSource,
        ServiceProvider provider,
        CapturingLoggerProvider capture,
        AiSpendClock clock,
        string providerName)
    {
        Fixture = fixture;
        Database = database;
        DataSource = dataSource;
        Provider = provider;
        Capture = capture;
        Clock = clock;
        ProviderName = providerName;
        OwnerConnectionString = fixture.OwnerConnectionString(database.Name);
        AppConnectionString = fixture.AppConnectionString(database.Name);
    }

    internal PostgresTenancyFixture Fixture { get; }

    internal DedicatedDatabase Database { get; }

    internal NpgsqlDataSource DataSource { get; }

    internal ServiceProvider Provider { get; }

    internal CapturingLoggerProvider Capture { get; }

    internal AiSpendClock Clock { get; }

    internal string ProviderName { get; }

    internal string OwnerConnectionString { get; }

    internal string AppConnectionString { get; }

    internal Tenant Primary { get; private set; } = null!;

    internal static Task<AiSpendTestWorld> StartAsync(
        PostgresTenancyFixture fixture,
        IHealingLlmProvider? adapter = null,
        Action<IServiceCollection>? configure = null,
        string provider = HealingProviderSelection.Mock,
        string environmentName = "Development",
        string? baseAddress = null,
        string? apiKeySecret = null,
        long? capMicro = null,
        long holdMicro = DefaultHoldMicro,
        ISecretProvider? secrets = null,
        ITaskAlertSink? alerts = null) =>
        fixture.StartDedicatedAsync(async database =>
        {
            var name = database.Name;
            var clock = new AiSpendClock();
            var capture = new CapturingLoggerProvider();
            var dataSource = NpgsqlDataSource.Create(fixture.AppConnectionString(name));
            var services = new ServiceCollection();
            services.AddSingleton(dataSource);
            services.AddEvidgateTenancy();
            services.AddHealingCreditSupport();
            services.AddLogging(logging => logging.AddProvider(capture));
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton<IWorkerSchedDataSource>(new AiSpendSweepRoleSource(fixture, name));
            services.AddHealingModule(
                HealingLlmTestConfiguration.Build(provider, baseAddress, apiKeySecret),
                HealingLlmTestConfiguration.Host(environmentName));
            services.Configure<HealingLlmOptions>(options =>
                options.ReservedCostPerCall = holdMicro / 2m / 1_000_000m);
            if (capMicro is { } cap)
            {
                services.PostConfigure<HealingProviderOptions>(options =>
                    options.GlobalDailyCapMicro = cap.ToString(CultureInfo.InvariantCulture));
            }

            if (adapter is not null)
            {
                services.Replace(ServiceDescriptor.Singleton(adapter));
            }

            if (secrets is not null)
            {
                services.RemoveAll<ISecretProvider>();
                services.AddSingleton(secrets);
            }

            if (alerts is not null)
            {
                services.Replace(ServiceDescriptor.Singleton(alerts));
            }

            configure?.Invoke(services);
            var built = services.BuildServiceProvider();
            var providerName = built.GetRequiredService<IOptions<HealingProviderOptions>>().Value.ProviderName
                ?? throw new InvalidOperationException("the test world needs a selected provider");
            var world = new AiSpendTestWorld(fixture, database, dataSource, built, capture, clock, providerName);
            world.Primary = await world.AddTenantAsync().ConfigureAwait(false);
            return world;
        });

    /// <summary>Creates one tenant with its project, consent, credit grant and today's budget row.</summary>
    internal async Task<Tenant> AddTenantAsync(long grantMicro = DefaultGrantMicro)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var orgSlug = Unique.Slug("ai-spend");
        var projectSlug = Unique.Slug("checkout");
        await using (var seed = await TenantScope.BeginAsync(OwnerConnectionString))
        {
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

        var optin = await HealingLlmOptInTestSupport.SeedActiveOptInAsync(OwnerConnectionString, org, ProviderName);
        await HealingLlmCreditTestSupport.GrantAsync(Provider, org, project, grantMicro);

        await using (var seed = await TenantScope.BeginAsync(OwnerConnectionString))
        {
            await seed.ExecuteAsync(
                """
                insert into public.healing_llm_budget
                    (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens, used_cost, used_tokens)
                values
                    (@id, @org_id, @project_id, 'daily', (now() at time zone 'utc')::date, 1000, 10000000, 0, 0)
                """,
                ("id", Guid.CreateVersion7()),
                ("org_id", org),
                ("project_id", project));
            await seed.CommitAsync();
        }

        return new Tenant(org, project, optin);
    }

    internal Task<Result<HealingLlmInvocation>> InvokeAsync(
        Tenant tenant,
        HealingLlmRequest? request = null,
        CancellationToken cancellationToken = default) =>
        InvokeCoreAsync(tenant, request, null, cancellationToken);

    /// <summary>One call whose credit and row id the caller chooses.</summary>
    internal Task<Result<HealingLlmInvocation>> InvokeUnderAsync(
        Tenant tenant,
        Guid callId,
        CancellationToken cancellationToken = default) =>
        InvokeCoreAsync(tenant, null, callId, cancellationToken);

    private async Task<Result<HealingLlmInvocation>> InvokeCoreAsync(
        Tenant tenant,
        HealingLlmRequest? request,
        Guid? callId,
        CancellationToken cancellationToken)
    {
        var token = cancellationToken == default ? TestContext.Current.CancellationToken : cancellationToken;
        await using var services = Provider.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<HealingLlmGateway>();
        return await gateway.InvokeAsync(tenant.Org, request ?? Request(tenant.Project), token, callId)
            .ConfigureAwait(false);
    }

    /// <summary>The seam's view of one call id, read inside its tenant scope.</summary>
    internal async Task<AuthoringLlmCallRecord> FindCallAsync(Tenant tenant, Guid callId)
    {
        var token = TestContext.Current.CancellationToken;
        await using var services = Provider.CreateAsyncScope();
        var seam = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(tenant.Org, tenant.Project, readOnlyTransaction: true, token).ConfigureAwait(false);
        return await seam.FindCallAsync(tenant.Org, callId, token).ConfigureAwait(false);
    }

    internal static HealingLlmRequest Request(Guid project, string? responseSchema = null, string payload = Payload) =>
        new(project, HealingLlmPurposes.AuthoringGeneration, null, null, Model, PromptVersion, payload, responseSchema);

    internal static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!condition())
        {
            if (cts.IsCancellationRequested)
            {
                return condition();
            }

            try
            {
                await Task.Delay(15, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return condition();
            }
        }

        return true;
    }

    internal static string ReasonOf(Result<HealingLlmInvocation> result)
    {
        result.IsSuccess.ShouldBeFalse("the call was expected to be refused");
        result.Error!.Details.ShouldNotBeNull();
        return result.Error.Details!.ShouldHaveSingleItem().Reason;
    }

    internal async Task<T> InTenantAsync<T>(Tenant tenant, Func<IServiceProvider, CancellationToken, Task<T>> work)
    {
        var token = TestContext.Current.CancellationToken;
        await using var services = Provider.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(tenant.Org, tenant.Project, false, token).ConfigureAwait(false);
        var result = await work(provider, token).ConfigureAwait(false);
        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    internal async Task RunReaperAsync()
    {
        var handler = Provider.GetRequiredService<AiCreditReserveReaperTaskHandler>();
        await handler.HandleAsync(new AiCreditReserveReaperPayload(), null, TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
    }

    internal async Task SeedSwitchAsync(Tenant tenant, string mode, string scope = "tenant")
    {
        var (sql, parameters) = scope switch
        {
            "system" => (
                """
                insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at)
                values (@id, 'system', null, null, @mode, null, @set_by, now())
                """,
                new (string, object)[] { ("id", Guid.CreateVersion7()), ("mode", mode), ("set_by", Guid.CreateVersion7()) }),
            "project" => (
                """
                insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at)
                values (@id, 'project', @org_id, @project_id, @mode, null, @set_by, now())
                """,
                new (string, object)[]
                {
                    ("id", Guid.CreateVersion7()),
                    ("org_id", tenant.Org),
                    ("project_id", tenant.Project),
                    ("mode", mode),
                    ("set_by", Guid.CreateVersion7()),
                }),
            _ => (
                """
                insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at)
                values (@id, 'tenant', @org_id, null, @mode, null, @set_by, now())
                """,
                new (string, object)[]
                {
                    ("id", Guid.CreateVersion7()),
                    ("org_id", tenant.Org),
                    ("mode", mode),
                    ("set_by", Guid.CreateVersion7()),
                }),
        };

        await using var seed = await TenantScope.BeginAsync(OwnerConnectionString);
        await seed.ExecuteAsync(sql, parameters);
        await seed.CommitAsync();
    }

    /// <summary>Installs a trigger that raises on every insert into <paramref name="table"/>.</summary>
    internal Task FailInsertsAsync(string table, string trigger) =>
        ExecuteAsync($"""
            create or replace function public.ai_spend_test_raise() returns trigger language plpgsql as $$
            begin raise exception 'forced test failure' using errcode = 'P0001'; end $$;
            drop trigger if exists {trigger} on public.{table};
            create trigger {trigger} before insert on public.{table} for each row
              execute function public.ai_spend_test_raise();
            grant execute on function public.ai_spend_test_raise() to evidgate_app;
            """);

    internal Task DropTriggerAsync(string table, string trigger) =>
        ExecuteAsync($"drop trigger if exists {trigger} on public.{table}");

    internal async Task UpdateAccountPeriodAsync(Guid org, long? periodCapMicro, DateOnly? periodStart, long? periodSpentMicro)
    {
        await using var connection = await Fixture.OpenSuperuserAsync(Database.Name);
        await using var command = new NpgsqlCommand(
            """
            update public.ai_credit_account
               set period_cap_micro = @cap,
                   period_start = @start,
                   period_spent_micro = coalesce(@spent, period_spent_micro)
             where org_id = @org
            """,
            connection);
        command.Parameters.AddWithValue("cap", (object?)periodCapMicro ?? DBNull.Value);
        command.Parameters.AddWithValue("start", (object?)periodStart ?? DBNull.Value);
        command.Parameters.AddWithValue("spent", (object?)periodSpentMicro ?? DBNull.Value);
        command.Parameters.AddWithValue("org", org);
        (await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    internal async Task MoveTodaySpendToYesterdayAsync(Guid org)
    {
        await ExecuteAsync($"""
            update public.ai_spend_global set day = day - 1 where day = (now() at time zone 'utc')::date;
            update public.ai_credit_open_reserve set reserved_at = reserved_at - interval '1 day'
             where org_id = '{org:D}';
            """);
    }

    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync().ConfigureAwait(false);
        await DataSource.DisposeAsync().ConfigureAwait(false);
        await Database.DisposeAsync().ConfigureAwait(false);
    }

    internal sealed record Tenant(Guid Org, Guid Project, Guid OptInId);

    internal sealed record SpendCallRow(
        Guid Id,
        string Status,
        int Attempt,
        int Tokens,
        decimal Cost,
        long? CostMicro,
        string? UnavailableReason,
        Guid? OptinId,
        string? RequestHash);

    internal sealed record SpendIntentRow(
        Guid Id,
        Guid OptInId,
        string RequestHash,
        DateTimeOffset? ResolvedAt,
        Guid? CallId,
        Guid? CreditCallId,
        int Attempt,
        int Tokens,
        decimal Cost);

    internal sealed record CreditEntryRow(string Kind);
}

