using Evidgate.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The imported key is (producer, suite, name): two suites, two producers and two pairs that collide under plain
/// concatenation each yield their own row.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportKeyTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task SameName_TwoSuites_AndTwoProducers_AndConcatenationCollision_YieldSeparateRows()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);

        var dropped = await world.RecordAsync(
            new ObservedCaseIdentity("suite-a", "same"),
            new ObservedCaseIdentity("suite-b", "same"),
            new ObservedCaseIdentity("ab", "c"),
            new ObservedCaseIdentity("a", "bc"));

        dropped.ShouldBe(0);
        var rows = await world.RowsAsync();
        rows.Count.ShouldBe(4);
        rows.Select(row => (row.SuiteKey, row.Name))
            .ShouldBe([("suite-a", "same"), ("suite-b", "same"), ("ab", "c"), ("a", "bc")], ignoreOrder: true);
        rows.ShouldAllBe(row => row.State == "unmapped" && row.ProducerId == CaseImportWorld.Producer);

        var otherProducer = await world.RecordAsync("jest-json", new ObservedCaseIdentity("suite-a", "same"));
        otherProducer.ShouldBe(0);
        (await world.RowsAsync()).Count(row => row.Name == "same").ShouldBe(3);
    }

    [Fact]
    public async Task SameName_TrimmedSuiteKey_CollapsesToOneRow()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);

        await world.RecordAsync(new ObservedCaseIdentity(" suite-a ", "same"), new ObservedCaseIdentity("suite-a", "same"));

        var rows = await world.RowsAsync();
        rows.Count.ShouldBe(1);
        rows[0].SuiteKey.ShouldBe("suite-a");
    }
}
