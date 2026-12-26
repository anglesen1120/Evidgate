using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>The functions whose guard is not an organization argument, and the views.</summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class DefinersCrossOrgTests(RedTeamFixture red) : RedTeamTest(red)
{
    public static TheoryData<string> Views => new(DefinerCatalogue.Views);

    [Theory, Attack(AttackClass.DefinerFunctions)]
    [MemberData(nameof(Views))]
    public async Task AView_UnderOneTenant_ShowsOnlyThatOrgsRows(string view)
    {
        var call = new DefinerCall(view);

        var mine = string.Join('\n', await call.RunAsync(Red, Red.Attacker.Id));

        mine.ShouldContain(Red.Definers.Attacker.OutboxId.ToString());
        mine.ShouldNotContain(Red.Definers.Victim.OutboxId.ToString());
        mine.ShouldNotContain(Red.VictimOrg.Id.ToString());
        Red.Victim.AssertNoForeign(mine, view);
        (await call.RunAsync(Red, null)).ShouldBeEmpty();
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task UsagePriceInsertGlobal_InsideATenant_IsRefused()
    {
        var call = new DefinerCall(
            "evidgate.usage_price_insert_global(@id, 'results', 0.01, 'USD', '1990-01-01Z', '1990-01-02Z', null, 'redteam')",
            ("id", Guid.CreateVersion7()));

        (await call.RunAsync(Red, Red.Attacker.Id)).ShouldBe(["error 23514"]);
        (await call.RunAsync(Red, Red.VictimOrg.Id)).ShouldBe(["error 23514"]);

        // The control never writes a price: with no metric, a call outside a tenant passes the guard and the
        // insert itself refuses it.
        var unpriced = new DefinerCall(
            "evidgate.usage_price_insert_global(@id, null, 0.01, 'USD', '1990-01-01Z', '1990-01-02Z', null, 'redteam')",
            ("id", Guid.CreateVersion7()));
        (await unpriced.RunAsync(Red, null)).ShouldBe(["error 23502"]);
    }

    [Fact, Attack(AttackClass.DefinerFunctions)]
    public async Task DataProtectionKeyRing_IsPlatformWide_AndNamesNoOrganization()
    {
        await using var scope = await TenantScope.BeginAsync(Red.AppConnectionString, Red.Attacker.Id);
        var name = "redteam-" + Guid.NewGuid().ToString("N");
        _ = await scope.ExecuteAsync("select evidgate_resolve.data_protection_key_store(@name, '<key/>')", ("name", name));

        var ring = await scope.ScalarAsync<string>(
            "select string_agg(t::text, E'\\n') from evidgate_resolve.data_protection_key_list() as t");

        ring.ShouldContain(name);
        Red.Victim.AssertNoForeign(ring, "data_protection_key_list");
    }
}
