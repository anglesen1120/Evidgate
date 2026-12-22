using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Domain;
using Evidgate.Modules.Usage.Contracts;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.AiCreditTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>The credit writer on a real database: balance, ledger row per entry, replay, refusals, rollback and serialization.</summary>
[Trait("Category", "Docker")]
public sealed class AiCreditWriterTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AiCreditWriterTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Grant_CreatesTheAccount_AndWritesOneEntryAndOneLedgerRow()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);

        var outcome = await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000_000, "g1", "welcome"));

        outcome.Replayed.ShouldBeFalse();
        outcome.AvailableMicro.ShouldBe(1_000_000);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("1000000|0");
        var ledger = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select metric || '|' || quantity::text || '|' || unit || '|' || billing_key from public.usage_ledger_entry where org_id = '{world.Org:D}'");
        ledger.ShouldBe("ai_credit|1000000|micro_credit_grant|ai:grant:g1");
        (await _fixture.ScalarAsync<string>(
            world.Database,
            $"select actor || '|' || reason from public.ai_credit_entry where org_id = '{world.Org:D}'")).ShouldBe($"{AuditActorTypes.System}:system|welcome");
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'ai_credit.entry_appended' and object_id = '{outcome.EntryId:D}'")).ShouldBe(1);
    }

    [Fact]
    public async Task EverySequenceOfKinds_LeavesTheAccountEqualToTheEntrySum_AndOneLedgerRowPerEntry()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var callA = await world.SeedCallAsync();
        var callB = await world.SeedCallAsync();

        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        await world.AppendedAsync(world.ReserveFor(callA, 400));
        await world.AppendedAsync(ForCall(CreditEntryKind.Consume, 250, callA));
        await world.AppendedAsync(world.ReserveFor(callB, 300));
        await world.AppendedAsync(ForCall(CreditEntryKind.Refund, 300, callB));
        await world.AppendedAsync(CallLess(CreditEntryKind.Expire, 50));
        var last = await world.AppendedAsync(CallLess(CreditEntryKind.Adjust, -20, reason: "correction"));

        // available: +1000 -400 +150 -300 +300 -50 -20; reserved: +400 -400 +300 -300.
        (last.AvailableMicro, last.ReservedMicro).ShouldBe((680L, 0L));
        (await world.AccountIsFoldAsync()).ShouldBe("680|0");

        var consumed = await _fixture.ScalarAsync<string>(
            world.Database,
            $"select kind || '|' || amount_micro || '|' || released_micro || '|' || project_id from public.ai_credit_entry where org_id = '{world.Org:D}' and call_id = '{callA:D}' and kind = 'consume'");
        consumed.ShouldBe($"consume|250|400|{world.Project:D}");

        (await world.CountAsync("ai_credit_entry")).ShouldBe(7);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.usage_ledger_entry l join public.ai_credit_entry e on e.org_id = l.org_id and e.billing_key = l.billing_key where l.org_id = '{world.Org:D}' and l.metric = 'ai_credit'")).ShouldBe(7);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.usage_ledger_entry where org_id = '{world.Org:D}' and metric = 'ai_credit' and (quantity < 0 or project_id is distinct from '{world.Project:D}'::uuid) and billing_key like 'ai:{callA:D}:%'")).ShouldBe(0);
    }

    [Fact]
    public async Task Reserve_BeyondTheAvailableBalance_IsRefused_WithNoEntryAndNoLedgerRow()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));

        var refused = await world.AppendAsync(world.ReserveFor(call, 101));

        refused.IsSuccess.ShouldBeFalse();
        refused.Error!.Code.ShouldBe(AiCreditWriter.ExhaustedCode);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("100|0");
    }

    [Fact]
    public async Task Reserve_WithoutAnAccount_IsRefusedAsExhausted()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();

        var refused = await world.AppendAsync(world.ReserveFor(call, 1));

        refused.Error!.Code.ShouldBe(AiCreditWriter.ExhaustedCode);
        (await world.CountAsync("ai_credit_account")).ShouldBe(0);
        (await world.AccountAsync()).ShouldBe("none");
    }

    [Fact]
    public async Task Replay_WithTheSamePayload_WritesNothingSecond_AndReturnsTheFirstEntry()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 500, "g"));
        var first = await world.AppendedAsync(world.ReserveFor(call, 200));

        var replay = await world.AppendedAsync(world.ReserveFor(call, 200));
        var grantReplay = await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 500, "g"));

        replay.Replayed.ShouldBeTrue();
        replay.EntryId.ShouldBe(first.EntryId);
        (replay.AvailableMicro, replay.ReservedMicro).ShouldBe((300L, 200L));
        grantReplay.Replayed.ShouldBeTrue();
        (await world.CountAsync("ai_credit_entry")).ShouldBe(2);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(2);
        (await world.AccountIsFoldAsync()).ShouldBe("300|200");
    }

    [Fact]
    public async Task Replay_WithADifferentPayload_IsAKeyConflict_AndChangesNothing()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 500, "g"));
        await world.AppendedAsync(world.ReserveFor(call, 200));

        var otherAmount = await world.AppendAsync(world.ReserveFor(call, 250));
        var otherGrant = await world.AppendAsync(CallLess(CreditEntryKind.Grant, 501, "g"));

        otherAmount.Error!.Code.ShouldBe(AiCreditWriter.KeyConflictCode);
        otherGrant.Error!.Code.ShouldBe(AiCreditWriter.KeyConflictCode);
        (await world.AccountIsFoldAsync()).ShouldBe("300|200");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(2);
    }

    [Fact]
    public async Task ALedgerKeyHoldingOtherWork_RefusesTheEntry_WithoutWritingIt()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var key = AiCreditWriter.BillingKey(CallLess(CreditEntryKind.Grant, 10, "taken"));
        await world.RecordLedgerAsync(new UsageEntryInput(key, UsageMetric.AiCredit, null, 99m, "micro_credit_grant", DateTimeOffset.UtcNow.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.UtcNow));

        var refused = await world.AppendAsync(CallLess(CreditEntryKind.Grant, 10, "taken"));

        refused.Error!.Code.ShouldBe(AiCreditWriter.KeyConflictCode);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(0);
    }

    [Fact]
    public async Task ALedgerFailure_LeavesNoEntry_NoAccountChange_AndNoLedgerRow()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));

        var thrown = await Should.ThrowAsync<InvalidOperationException>(() =>
            world.InScopeWithLedgerAsync(
                new ThrowingLedger(),
                (writer, token) => writer.AppendAsync(world.Org, CallLess(CreditEntryKind.Grant, 50), token)));

        thrown.Message.ShouldContain("no open period");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("100|0");
    }

    [Fact]
    public async Task ARolledBackScope_LeavesNoEntryLedgerRowAuditRowOrAccount()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);

        var result = await world.InScopeAsync((writer, token) => writer.AppendAsync(world.Org, CallLess(CreditEntryKind.Grant, 75), token), commit: false);

        result.IsSuccess.ShouldBeTrue();
        (await world.CountAsync("ai_credit_account")).ShouldBe(0);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(0);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(0);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = 'ai_credit.entry_appended'")).ShouldBe(0);
    }

    [Fact]
    public async Task Settlement_OfAnotherTenantsCall_IsNotFound()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await using var other = await AiCreditTestWorld.StartAsync(_fixture);
        var foreign = await other.SeedCallAsync();
        await other.AppendedAsync(CallLess(CreditEntryKind.Grant, 500));
        await other.AppendedAsync(other.ReserveFor(foreign, 100));
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 500));

        var consume = await world.AppendAsync(ForCall(CreditEntryKind.Consume, 10, foreign));
        var refund = await world.AppendAsync(ForCall(CreditEntryKind.Refund, 100, foreign));

        consume.Error!.Status.ShouldBe(404);
        refund.Error!.Status.ShouldBe(404);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("500|0");
    }

    [Theory]
    [InlineData((int)CreditEntryKind.Grant, 0L, "k", null)]
    [InlineData((int)CreditEntryKind.Grant, -1L, "k", null)]
    [InlineData((int)CreditEntryKind.Adjust, 0L, "k", null)]
    [InlineData((int)CreditEntryKind.Adjust, long.MinValue, "k", null)]
    [InlineData((int)CreditEntryKind.Grant, 1L, null, null)]
    [InlineData((int)CreditEntryKind.Grant, 1L, "", null)]
    [InlineData((int)CreditEntryKind.Grant, 1L, "nul\0", null)]
    [InlineData((int)CreditEntryKind.Grant, 1L, "k", "")]
    [InlineData((int)CreditEntryKind.Grant, 1L, "k", "nul\0reason")]
    public async Task InvalidRequests_AreRefusedBeforeAnyWrite(int kind, long amount, string? key, string? reason)
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);

        var refused = await world.AppendAsync(new CreditEntryRequest((CreditEntryKind)kind, amount, null, key, reason));

        refused.Error!.Status.ShouldBe(422);
        (await world.CountAsync("ai_credit_account")).ShouldBe(0);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(0);
    }

    [Fact]
    public async Task InvalidProject_IsRefusedWithNoWrite_ForCallLessAndReserveEntries()
    {
        await using var fresh = await AiCreditTestWorld.StartAsync(_fixture);
        await using var other = await AiCreditTestWorld.StartAsync(_fixture);

        // A bad project on a brand-new tenant is refused before the account or any entry exists.
        var refused = await fresh.AppendAsync(new CreditEntryRequest(CreditEntryKind.Grant, 10, null, "p", null, other.Project));
        refused.Error!.Code.ShouldBe("request_invalid");
        (await fresh.CountAsync("ai_credit_account")).ShouldBe(0);
        (await fresh.CountAsync("ai_credit_entry")).ShouldBe(0);
        (await fresh.CountAsync("usage_ledger_entry")).ShouldBe(0);

        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));
        var call = await world.SeedCallAsync();

        var callLess = await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Grant, 10, null, "q", null, other.Project));
        var reserve = await world.AppendAsync(world.ReserveFor(call, 10, other.Project));

        callLess.Error!.Code.ShouldBe("request_invalid");
        reserve.Error!.Code.ShouldBe("request_invalid");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe("100|0");
    }

    [Fact]
    public async Task CallBinding_IsEnforced_BothWays_AndAReserveNamesItsProject()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var call = await world.SeedCallAsync();

        (await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Reserve, 1, null, "k", null, world.Project))).Error!.Status.ShouldBe(422);
        (await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Grant, 1, call, null, null))).Error!.Status.ShouldBe(422);
        (await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Reserve, 1, call, "k", null, world.Project))).Error!.Status.ShouldBe(422);
        (await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Reserve, 1, null, null, null, world.Project))).Error!.Status.ShouldBe(422);
        (await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Reserve, 1, call, null, null))).Error!.Status.ShouldBe(422);
        (await world.AppendAsync(new CreditEntryRequest(CreditEntryKind.Reserve, 1, call, null, null, Guid.Empty))).Error!.Status.ShouldBe(422);
    }

    [Fact]
    public async Task ConcurrentReserves_SerializeOnTheAccountRow_AndNeverOverdraw()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 100));
        var calls = new List<Guid>();
        for (var index = 0; index < 20; index++)
        {
            calls.Add(await world.SeedCallAsync());
        }

        var results = await Task.WhenAll(calls.Select(call => world.AppendAsync(world.ReserveFor(call, 10))));

        results.Count(result => result.IsSuccess).ShouldBe(10);
        results.Where(result => !result.IsSuccess).ShouldAllBe(result => result.Error!.Code == AiCreditWriter.ExhaustedCode);
        (await world.AccountIsFoldAsync()).ShouldBe("0|100");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(11);
    }

    [Fact]
    public async Task ConcurrentSameKeyReserves_YieldOneEntryAndOneReplay()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 500));
        var call = await world.SeedCallAsync();
        var request = world.ReserveFor(call, 200);

        var results = await Task.WhenAll(world.AppendAsync(request), world.AppendAsync(request));

        results.ShouldAllBe(result => result.IsSuccess);
        results.Count(result => result.Value.Replayed).ShouldBe(1);
        results[0].Value.EntryId.ShouldBe(results[1].Value.EntryId);
        (await world.CountAsync("ai_credit_entry")).ShouldBe(2);
        (await world.CountAsync("usage_ledger_entry")).ShouldBe(2);
        (await world.AccountIsFoldAsync()).ShouldBe("300|200");
    }

    [Fact]
    public async Task Balance_AtTheTopOfTheRange_RefusesAGrantInsteadOfOverflowing()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, long.MaxValue));

        var refused = await world.AppendAsync(CallLess(CreditEntryKind.Grant, 1));

        refused.IsSuccess.ShouldBeFalse();
        (await world.CountAsync("ai_credit_entry")).ShouldBe(1);
        (await world.AccountIsFoldAsync()).ShouldBe($"{long.MaxValue}|0");
    }

    [Fact]
    public async Task Consume_ReleasesTheWholeHold_AndLeavesUnusedCreditAvailable()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var a = await world.SeedCallAsync();
        var b = await world.SeedCallAsync();
        var noReserve = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        await world.AppendedAsync(world.ReserveFor(a, 100));
        await world.AppendedAsync(world.ReserveFor(b, 100));

        // Call b holds a reserve too, so the account-wide reserved total cannot stand in for a's own reserve.
        (await world.AppendAsync(ForCall(CreditEntryKind.Consume, 101, a))).Error!.Status.ShouldBe(422);
        var consumed = await world.AppendedAsync(ForCall(CreditEntryKind.Consume, 60, a));
        (consumed.AvailableMicro, consumed.ReservedMicro).ShouldBe((840L, 100L));

        var replay = await world.AppendedAsync(ForCall(CreditEntryKind.Consume, 60, a));
        replay.Replayed.ShouldBeTrue();
        (await world.AppendAsync(ForCall(CreditEntryKind.Consume, 50, a))).Error!.Code.ShouldBe(AiCreditWriter.KeyConflictCode);
        (await world.AppendAsync(ForCall(CreditEntryKind.Refund, 100, a))).Error!.Code.ShouldBe(AiCreditWriter.AlreadySettledCode);
        (await world.AppendAsync(ForCall(CreditEntryKind.Consume, 1, noReserve))).Error!.Status.ShouldBe(404);

        (await world.AccountIsFoldAsync()).ShouldBe("840|100");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(4);
    }

    [Fact]
    public async Task Refund_ReleasesTheWholeHold_AndBlocksAConsume()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var a = await world.SeedCallAsync();
        await world.AppendedAsync(CallLess(CreditEntryKind.Grant, 1_000));
        await world.AppendedAsync(world.ReserveFor(a, 100));

        (await world.AppendAsync(ForCall(CreditEntryKind.Refund, 99, a))).Error!.Status.ShouldBe(422);
        var refunded = await world.AppendedAsync(ForCall(CreditEntryKind.Refund, 100, a));
        (refunded.AvailableMicro, refunded.ReservedMicro).ShouldBe((1_000L, 0L));
        (await world.AppendedAsync(ForCall(CreditEntryKind.Refund, 100, a))).Replayed.ShouldBeTrue();
        (await world.AppendAsync(ForCall(CreditEntryKind.Consume, 10, a))).Error!.Code.ShouldBe(AiCreditWriter.AlreadySettledCode);

        (await world.AccountIsFoldAsync()).ShouldBe("1000|0");
        (await world.CountAsync("ai_credit_entry")).ShouldBe(3);
    }

    [Fact]
    public async Task Replay_BindsTheProject_AndTheExactAmount()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var big = 9_007_199_254_740_992L;
        var request = new CreditEntryRequest(CreditEntryKind.Grant, big, null, "p", null, world.Project);
        await world.AppendedAsync(request);

        (await world.AppendedAsync(request)).Replayed.ShouldBeTrue();
        (await world.AppendAsync(request with { ProjectId = null })).Error!.Code.ShouldBe(AiCreditWriter.KeyConflictCode);
        (await world.AppendAsync(request with { AmountMicro = big + 1 })).Error!.Code.ShouldBe(AiCreditWriter.KeyConflictCode);
    }

    [Fact]
    public async Task Reason_IsBoundedInCodePoints_AsTheColumnCheckCountsThem()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);

        var fits = new string('a', 250) + string.Concat(Enumerable.Repeat("\U0001F600", 250));
        (await world.AppendAsync(CallLess(CreditEntryKind.Grant, 1, reason: fits))).IsSuccess.ShouldBeTrue();
        (await world.AppendAsync(CallLess(CreditEntryKind.Grant, 1, reason: fits + "a"))).IsSuccess.ShouldBeFalse();
        (await world.AccountIsFoldAsync()).ShouldBe("1|0");
    }

    private sealed class ThrowingLedger : IUsageLedger
    {
        public Task<UsageBatchResult> RecordAsync(RecordUsageBatchRequest request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("no open period");

        public Task<UsageEntryRecord?> FindAsync(string billingKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
