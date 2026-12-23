using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.AiCreditTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The credit meter on a real database: reserve before the provider is asked, then one settlement that either consumes
/// the actual cost or refunds the whole hold; replays and other settlements never write.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiCreditMeterTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AiCreditMeterTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Reserve_WithoutAnAccount_OrBeyondTheBalance_IsExhausted_WithNoWrite()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();

        var noAccount = await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, call, 10, ct));
        noAccount.Error!.Code.ShouldBe(AiCreditWriter.ExhaustedCode);
        (await world.CountAsync("ai_credit_account")).ShouldBe(0);

        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));
        var tooMuch = await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, call, 101, ct));
        tooMuch.Error!.Code.ShouldBe(AiCreditWriter.ExhaustedCode);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);

        var held = await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, call, 100, ct));
        held.IsSuccess.ShouldBeTrue();
        (held.Value.AvailableMicro, held.Value.ReservedMicro).ShouldBe((0L, 100L));
        (await world.AccountIsFoldAsync()).ShouldBe("0|100");
    }

    [Fact]
    public async Task Settle_Consume_ReplaysWithoutWriting_AndAnotherSettlementReturnsFalse()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        (await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, call, 300, ct))).IsSuccess.ShouldBeTrue();

        var settled = await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 300, 200, 200, ct));
        settled.ShouldBeTrue();
        // grant 1000; reserve 300 -> 700|300; consume 200 of a 300 hold releases 300 -> available +100, reserved -300.
        (await world.AccountIsFoldAsync()).ShouldBe("800|0");
        var rows = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select string_agg(kind || '|' || amount_micro || '|' || coalesce(released_micro::text, 'null'), ';' order by kind) from public.ai_credit_entry where org_id = '{world.Org:D}' and call_id = '{call:D}'");
        rows.ShouldBe("consume|200|300;reserve|300|null");

        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 300, 200, 200, ct))).ShouldBeTrue();
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 300, 150, 150, ct))).ShouldBeFalse();
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 300, 0, 0, ct))).ShouldBeFalse();

        (await world.CountAsync("ai_credit_entry")).ShouldBe(3);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(3);
        (await world.AccountIsFoldAsync()).ShouldBe("800|0");
    }

    [Fact]
    public async Task Settle_ZeroConsumed_RefundsTheWholeHold_AndAConsumeAfterwardsReturnsFalse()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 500));
        (await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, call, 200, ct))).IsSuccess.ShouldBeTrue();

        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 200, 0, 0, ct))).ShouldBeTrue();
        (await world.AccountIsFoldAsync()).ShouldBe("500|0");
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 200, 0, 0, ct))).ShouldBeTrue();
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 200, 100, 100, ct))).ShouldBeFalse();

        var refund = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select kind || '|' || amount_micro || '|' || released_micro from public.ai_credit_entry where org_id = '{world.Org:D}' and call_id = '{call:D}' and kind = 'refund'");
        refund.ShouldBe("refund|200|200");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(3);
        (await world.AccountIsFoldAsync()).ShouldBe("500|0");
    }

    [Fact]
    public async Task ConsumeAndRefundOfOneCall_AreMutuallyExclusive_WithAnotherReserveInFlight()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var a = await world.SeedCallAsync();
        var b = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        (await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, a, 100, ct))).IsSuccess.ShouldBeTrue();
        (await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, world.Project, b, 100, ct))).IsSuccess.ShouldBeTrue();
        (await world.AccountIsFoldAsync()).ShouldBe("800|200");

        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, a, 100, 40, 40, ct))).ShouldBeTrue();
        var beforeRefundAttempt = await world.AccountIsFoldAsync();
        beforeRefundAttempt.ShouldBe("860|100");

        // The other call's reserve is still in flight, so nothing account-wide may stand in for a's own release.
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, a, 100, 0, 0, ct))).ShouldBeFalse();
        (await world.AccountIsFoldAsync()).ShouldBe(beforeRefundAttempt);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(4);

        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, b, 100, 0, 0, ct))).ShouldBeTrue();
        var beforeConsumeAttempt = await world.AccountIsFoldAsync();
        beforeConsumeAttempt.ShouldBe("960|0");
        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, b, 100, 20, 20, ct))).ShouldBeFalse();
        (await world.AccountIsFoldAsync()).ShouldBe(beforeConsumeAttempt);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(5);
    }

    [Fact]
    public async Task ReserveRefundedByTheReaper_SettleReturnsFalseWithoutWriting()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();
        var project = world.Project;
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        (await world.MeterScopeAsync((meter, ct) => meter.ReserveAsync(world.Org, project, call, 150, ct))).IsSuccess.ShouldBeTrue();

        // What the reaper writes: a refund of the whole reserve by its call id, without needing a call row.
        (await world.AppendAsync(ForCall(CreditEntryKind.Refund, 150, call))).IsSuccess.ShouldBeTrue();
        (await world.AccountIsFoldAsync()).ShouldBe("1000|0");

        (await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 150, 80, 80, ct))).ShouldBeFalse();

        (await world.CountAsync("ai_credit_entry")).ShouldBe(3);
        (await world.AccountIsFoldAsync()).ShouldBe("1000|0");
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.ai_credit_entry where org_id = '{world.Org:D}' and call_id = '{call:D}' and kind = 'consume'")).ShouldBe(0);
    }

    [Fact]
    public async Task Settle_WithConsumptionOutsideTheReserve_Throws()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = Guid.CreateVersion7();

        await Should.ThrowAsync<ArgumentOutOfRangeException>(async () =>
            await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 100, 101, 0, ct)));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(async () =>
            await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 100, -1, 0, ct)));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(async () =>
            await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 0, 0, 0, ct)));
        (await world.CountAsync("ai_credit_entry")).ShouldBe(0);
    }

    [Fact]
    public async Task Settle_WithoutAReserve_Fails()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = Guid.CreateVersion7();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));

        await Should.ThrowAsync<InvalidOperationException>(async () =>
            await world.MeterScopeAsync((meter, ct) => meter.SettleAsync(world.Org, call, 100, 40, 40, ct)));

        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("100|0");
    }
}
