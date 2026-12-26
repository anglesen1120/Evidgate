using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// The exemption list: functions that answer without a tenant. A caller holding no key gets nothing from each, and
/// the same function with a real key does answer, so the refusal is not a broken call.
/// </summary>
[Collection(RedTeamSuite.Name)]
[Trait("Category", "Docker")]
public sealed class DefinersPreTenantTests(RedTeamFixture red) : RedTeamTest(red)
{
    public static TheoryData<string> Signatures => new(DefinerProbes.All.Select(probe => probe.Signature));

    [Theory, Attack(AttackClass.DefinerFunctions)]
    [MemberData(nameof(Signatures))]
    public async Task ADefiner_CalledWithoutAHeldKey_AnswersNothing(string signature)
    {
        var probe = DefinerProbes.All.Single(candidate => candidate.Signature == signature);

        foreach (var tenant in new Guid?[] { Red.Attacker.Id, null })
        {
            var blind = await probe.Blind(Red).RunAsync(Red, tenant);
            blind.ShouldBe(probe.Nothing, probe.Why);
        }

        var held = await probe.Held(Red).RunAsync(Red, null, commit: false);
        held.ShouldNotBe(probe.Nothing, "the held key must change the answer");
        held.ShouldNotContain(row => row.StartsWith("error ", StringComparison.Ordinal));
        Red.Victim.AssertNoForeign(string.Join('\n', held), signature);
        await VictimSessionsAreUntouchedAsync();
    }

    // Sessions have no org column, so the victim snapshot cannot see them.
    private async Task VictimSessionsAreUntouchedAsync()
    {
        await using var db = await Red.OpenSuperuserAsync();
        await using var command = new Npgsql.NpgsqlCommand(
            "select count(*) from public.session where id = any (@ids) and revoked_at is null and rotation_required_at is null", db);
        command.Parameters.AddWithValue("ids", Red.Definers.Victim.SessionIds.ToArray());
        var live = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        live.ShouldBe(Red.Definers.Victim.SessionIds.Count);
    }
}
