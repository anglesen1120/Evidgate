using Evidgate.Modules.Catalog.Contracts;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The unique-match rule: one matching registration proposes without binding, none leaves the row unmapped, two make
/// it conflicted, and a later single match does not clear the conflict.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseImportMatchingTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private readonly PostgresTenancyFixture _fixture = fixture;

    [Fact]
    public async Task MatchingRegistration_ProposesAndBindsNothing_ZeroLeavesUnmapped()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);
        await world.RecordAsync(
            new ObservedCaseIdentity("tests.test_payments", "test_one"),
            new ObservedCaseIdentity("tests.test_payments", "nobody"));

        var matched = (await world.RegisterCasesAsync(("tests/test_payments.py", "test_one")))[0];

        var rows = await world.RowsAsync();
        var one = rows.Single(row => row.Name == "test_one");
        one.State.ShouldBe("unmapped");
        one.ProposedCaseId.ShouldBe(matched);
        one.CaseId.ShouldBeNull();
        var none = rows.Single(row => row.Name == "nobody");
        none.State.ShouldBe("unmapped");
        none.ProposedCaseId.ShouldBeNull();
        none.CaseId.ShouldBeNull();
    }

    [Fact]
    public async Task TwoCandidates_MakeConflicted_AndALaterSingleMatchDoesNotClearIt()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);
        await world.RecordAsync(new ObservedCaseIdentity(string.Empty, "dup"));

        await world.RegisterCasesAsync(("tests/a.py", "dup"), ("tests/b.py", "dup"));

        var conflicted = (await world.RowsAsync()).Single();
        conflicted.State.ShouldBe("conflicted");
        conflicted.ProposedCaseId.ShouldBeNull();
        conflicted.CaseId.ShouldBeNull();

        await world.RegisterCasesAsync(("tests/c.py", "dup"));

        var after = (await world.RowsAsync()).Single();
        after.Id.ShouldBe(conflicted.Id);
        after.State.ShouldBe("conflicted");
        after.ProposedCaseId.ShouldBeNull();
        after.CaseId.ShouldBeNull();
    }

    [Fact]
    public async Task Proposal_ALaterSingleCandidateForADifferentCase_MakesConflicted()
    {
        await using var world = await CaseImportWorld.StartAsync(_fixture, hosts);
        await world.RecordAsync(new ObservedCaseIdentity(string.Empty, "dup"));
        var first = await world.RegisterCasesAsync(("tests/a.py", "dup"));
        (await world.RowsAsync()).Single().ProposedCaseId.ShouldBe(first[0]);

        await world.RegisterCasesAsync(("tests/b.py", "dup"));

        var after = (await world.RowsAsync()).Single();
        after.State.ShouldBe("conflicted");
        after.ProposedCaseId.ShouldBeNull();
        after.CaseId.ShouldBeNull();
    }
}
