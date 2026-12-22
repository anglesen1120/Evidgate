using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Usage.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.AiCreditTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A credit entry is also a usage ledger row, so the real ledger's issued-period guard runs on the credit writer: a
/// period with no open month after it refuses the entry through <see cref="LedgerNoOpenPeriodException"/> and leaves
/// no entry and no balance change.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCreditPeriodGuardTests
{
    private const string IssuedPeriod = "9999-12";

    private readonly PostgresTenancyFixture _fixture;

    public AiCreditPeriodGuardTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Grant_AndReserve_InAnIssuedPeriodWithNoMonthAfter_Throw_AndLeaveNoEntryOrBalanceChange()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));
        var call = await world.SeedCallAsync();
        await world.IssueStatementAsync(IssuedPeriod);
        var time = new FixedTimeProvider(new DateTimeOffset(9999, 12, 15, 12, 0, 0, TimeSpan.Zero));

        await Should.ThrowAsync<LedgerNoOpenPeriodException>(async () =>
            await world.InScopeWithTimeAsync(
                time,
                (writer, token) => writer.AppendAsync(world.Org, CallLess(CreditEntryKind.Grant, 50), token)));

        await Should.ThrowAsync<LedgerNoOpenPeriodException>(async () =>
            await world.InScopeWithTimeAsync(
                time,
                (writer, token) => writer.AppendAsync(world.Org, world.ReserveFor(call, 50), token)));

        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("100|0");
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
