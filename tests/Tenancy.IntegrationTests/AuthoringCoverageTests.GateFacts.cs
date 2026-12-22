using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>The gate metrics facts read's current-state counts against the covered-case fixture.</summary>
public sealed partial class AuthoringCoverageTests
{
    /// <summary>
    /// Live cases and links are counted now, a deleted case is not live, and coverage follows the case list's own
    /// archived-catalog-case exclusion.
    /// </summary>
    [Fact]
    public async Task GateFacts_CurrentState_CountsLiveLinksAndCoveredCases()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        var connectionString = _fixture.AppConnectionString(database);
        await using var api = TenancyApiFactory.GrantAll(connectionString);
        var tree = await AuthoringLinkTestData.SeedTreeAsync(_fixture, database);
        var cases = await SeedCasesAsync(_fixture, database, tree);
        var catalog = await SeedCatalogAsync(_fixture, database, tree);
        await SeedLinksAsync(_fixture, database, tree, cases, catalog);
        await ArchiveCatalogAsync(_fixture, database, catalog.Archived);
        await _fixture.ExecuteAsync(
            database,
            $"update public.manual_test_case set deleted_at = now() where id = '{cases[3]}'");

        await using var services = api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(tree.Org, tree.Project, true, TestContext.Current.CancellationToken);
        var facts = await provider.GetRequiredService<IAuthoringGateFactsReader>().ReadAsync(
            tree.Org, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), TestContext.Current.CancellationToken);

        facts.LiveCases.ShouldBe(4, "the deleted manual case is not live");
        facts.CoveredCases.ShouldBe(3, "only a live link to a non-archived catalog case covers");
        facts.ManualCaseLinks.ShouldBe(6, "the seeded links are counted regardless of the case's deletion");
    }
}
