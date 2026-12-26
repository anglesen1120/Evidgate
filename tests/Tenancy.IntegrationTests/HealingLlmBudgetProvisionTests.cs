using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The definer that opens a project's first daily budget: once, with the platform's caps, never over a row that
/// exists, and only inside the caller's own organization.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HealingLlmBudgetProvisionTests(PostgresTenancyFixture fixture)
{
    private const string Provision = "select evidgate.provision_healing_llm_budget(@org, @project)";
    private const string Rows = "select count(*) from public.healing_llm_budget where project_id = @project";

    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task TwoConcurrentFirstCalls_OpenExactlyOneRowWithTheDefaultCaps()
    {
        await using var world = await AiSpendTestWorld.StartAsync(_fixture);
        var tenant = world.Primary;
        await OwnerAsync(world, "delete from public.healing_llm_budget where project_id = @project", tenant.Project);

        var opened = await Task.WhenAll(ProvisionAsync(world, tenant), ProvisionAsync(world, tenant));

        opened.Count(first => first).ShouldBe(1);
        await using var read = await TenantScope.BeginAsync(world.OwnerConnectionString);
        (await read.ScalarAsync<long>(Rows, ("project", tenant.Project))).ShouldBe(1);
        (await read.ScalarAsync<string>(
            "select period_cap_cost::numeric(20,6)::text || '/' || period_cap_tokens from public.healing_llm_budget "
            + "where project_id = @project",
            ("project", tenant.Project))).ShouldBe("5.000000/5000000");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task RowOfAnyDay_IsNeverReplaced(int daysAgo)
    {
        await using var world = await AiSpendTestWorld.StartAsync(_fixture);
        var tenant = world.Primary;
        await OwnerAsync(
            world,
            "update public.healing_llm_budget set period_cap_cost = 0.25, period_start = period_start + "
            + daysAgo.ToString(System.Globalization.CultureInfo.InvariantCulture) + " where project_id = @project",
            tenant.Project);

        (await ProvisionAsync(world, tenant)).ShouldBeFalse();

        await using var read = await TenantScope.BeginAsync(world.OwnerConnectionString);
        (await read.ScalarAsync<long>(Rows, ("project", tenant.Project))).ShouldBe(1);
        (await read.ScalarAsync<decimal>(
            "select period_cap_cost from public.healing_llm_budget where project_id = @project",
            ("project", tenant.Project))).ShouldBe(0.25m);
    }

    [Fact]
    public async Task OtherOrganizationOrNoTenantContext_IsRefused()
    {
        await using var world = await AiSpendTestWorld.StartAsync(_fixture);
        var tenant = world.Primary;
        var other = await world.AddTenantAsync();

        foreach (var context in new Guid?[] { other.Org, null })
        {
            await using var scope = await TenantScope.BeginAsync(world.AppConnectionString, context);
            var error = await scope.CaptureErrorAsync(Provision, ("org", tenant.Org), ("project", tenant.Project));
            error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
        }
    }

    [Theory]
    [InlineData("select * from evidgate.healing_llm_default_caps()")]
    [InlineData("update public.healing_llm_budget set period_cap_cost = 1000000")]
    public async Task ApplicationRole_CannotReadTheDefaultOrRaiseACap(string sql)
    {
        await using var world = await AiSpendTestWorld.StartAsync(_fixture);
        var tenant = world.Primary;
        await using var scope = await TenantScope.BeginAsync(world.AppConnectionString, tenant.Org, tenant.Project);

        var error = await scope.CaptureErrorAsync(sql);

        error.SqlState.ShouldBe(PostgresErrorCodes.InsufficientPrivilege);
    }

    private static async Task<bool> ProvisionAsync(AiSpendTestWorld world, AiSpendTestWorld.Tenant tenant)
    {
        await using var scope = await TenantScope.BeginAsync(world.AppConnectionString, tenant.Org, tenant.Project);
        var opened = await scope.ScalarAsync<bool>(Provision, ("org", tenant.Org), ("project", tenant.Project));
        await scope.CommitAsync();
        return opened;
    }

    private static async Task OwnerAsync(AiSpendTestWorld world, string sql, Guid project)
    {
        await using var scope = await TenantScope.BeginAsync(world.OwnerConnectionString);
        (await scope.ExecuteAsync(sql, ("project", project))).ShouldBe(1);
        await scope.CommitAsync();
    }
}
