using System.Data.Common;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The transfer record that must be committed before a payload leaves: visible to another connection at send time,
/// left unresolved when settlement fails, and later recorded once by the reaper.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AiSpendTransferIntentTests(PostgresTenancyFixture fixture)
{
    private static readonly string[] RefundedKinds = { "grant", "refund", "reserve" };
    private readonly PostgresTenancyFixture _fixture = fixture;

    /// <summary>
    /// The provider itself reads the intent table from another connection: the unresolved row is already committed
    /// when the provider is reached, and the successful settlement resolves that row with the recorded call id.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_WhenProviderIsReached_UnresolvedTransferIntentIsAlreadyCommitted()
    {
        AiSpendTestWorld? started = null;
        var seenOpen = -1;
        var provider = new DelegateProvider(async (_, _, cancellationToken) =>
        {
            var startedWorld = started!;
            await using var connection = await startedWorld.Fixture.OpenSuperuserAsync(startedWorld.Database.Name);
            await using var command = new NpgsqlCommand(
                """
                select count(*)
                  from public.ai_transfer_intent
                 where org_id = @org and resolved_at is null
                   and optin_id is not null and request_hash like 'sha256:%'
                """,
                connection);
            command.Parameters.AddWithValue("org", startedWorld.Primary.Org);
            seenOpen = (int)(long)(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
            return new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m);
        });
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        started = world;
        var tenant = world.Primary;

        var result = await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        seenOpen.ShouldBe(1, "the intent must be committed before the provider is called");
        var intent = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        intent.OptInId.ShouldBe(tenant.OptInId);
        intent.RequestHash.ShouldStartWith("sha256:");
        intent.ResolvedAt.ShouldNotBeNull();
        intent.CallId.ShouldBe(result.Value!.CallId);
        intent.CreditCallId.ShouldBe(result.Value.CallId);
        intent.Attempt.ShouldBe(1);
    }

    /// <summary>A caller-chosen id is the credit hold, the consume and the reporting row of one accepted call.</summary>
    [Fact]
    public async Task InvokeAsync_CallerChosenCallId_IsTheReserveConsumeAndCallRow()
    {
        var chosen = Guid.CreateVersion7();
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        var result = await world.InvokeUnderAsync(tenant, chosen, TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value!.CallId.ShouldBe(chosen);
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Id.ShouldBe(chosen);
        var intent = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        intent.CreditCallId.ShouldBe(chosen);
        intent.CallId.ShouldBe(chosen);
        var entries = await world.CreditEntryCallsAsync(tenant.Org);
        entries.Single(entry => entry.Kind == "reserve").CallId.ShouldBe(chosen);
        entries.Single(entry => entry.Kind == "consume").CallId.ShouldBe(chosen);
        entries.ShouldNotContain(entry => entry.Kind == "refund");
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 500, 0L));
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        var record = await world.FindCallAsync(tenant, chosen);
        record.ShouldBe(new AuthoringLlmCallRecord(false, true, 500));
    }

    /// <summary>A caller-chosen id is refunded whole when the call ends unsuccessfully.</summary>
    [Fact]
    public async Task InvokeAsync_CallerChosenCallIdTimeout_RefundsUnderTheChosenId()
    {
        var chosen = Guid.CreateVersion7();
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Timeout, null, 0, 0m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;

        var result = await world.InvokeUnderAsync(tenant, chosen, TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue();
        result.Value!.CallId.ShouldBe(chosen);
        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Id.ShouldBe(chosen);
        row.Status.ShouldBe(HealingLlmStatuses.Timeout);
        var entries = await world.CreditEntryCallsAsync(tenant.Org);
        entries.Count(entry => entry.Kind == "reserve" && entry.CallId == chosen).ShouldBe(1);
        entries.Count(entry => entry.Kind == "refund" && entry.CallId == chosen).ShouldBe(1);
        entries.ShouldNotContain(entry => entry.Kind == "consume");
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.FindCallAsync(tenant, chosen)).ShouldBe(new AuthoringLlmCallRecord(false, true, 0));
    }

    /// <summary>
    /// A send whose settlement fails leaves the call pending under the chosen id; the resolver records its error row
    /// under that same id and Pending turns false.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_SettlementFailsAfterSend_ResolverRecordsUnderChosenId()
    {
        var chosen = Guid.CreateVersion7();
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        await world.FailInsertsAsync("healing_llm_call", "ai_spend_test_fail_call");

        await Should.ThrowAsync<DbException>(async () =>
            await world.InvokeUnderAsync(tenant, chosen, TestContext.Current.CancellationToken));

        var pending = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        pending.CreditCallId.ShouldBe(chosen);
        pending.ResolvedAt.ShouldBeNull();
        (await world.FindCallAsync(tenant, chosen)).ShouldBe(new AuthoringLlmCallRecord(true, false, 0));

        await world.DropTriggerAsync("healing_llm_call", "ai_spend_test_fail_call");
        world.Clock.Now = DateTimeOffset.UtcNow.AddHours(1);
        await world.RunReaperAsync();

        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Id.ShouldBe(chosen);
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        var resolved = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        resolved.ResolvedAt.ShouldNotBeNull();
        resolved.CallId.ShouldBe(chosen);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.FindCallAsync(tenant, chosen)).ShouldBe(new AuthoringLlmCallRecord(false, true, 0));
    }

    /// <summary>Reusing an accepted call id is refused before the provider and leaves no second hold.</summary>
    [Fact]
    public async Task InvokeAsync_ReusedCallId_RefusesWithoutSecondSend()
    {
        var chosen = Guid.CreateVersion7();
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        (await world.InvokeUnderAsync(tenant, chosen, TestContext.Current.CancellationToken))
            .IsSuccess.ShouldBeTrue();

        var reused = await world.InvokeUnderAsync(
            tenant, chosen, TestContext.Current.CancellationToken);

        AiSpendTestWorld.ReasonOf(reused).ShouldBe(HealingLlmRefusals.CallIdReused);
        provider.Calls.ShouldBe(1);
        (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem().Id.ShouldBe(chosen);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 500, 0L));
        (await world.OpenReserveCountAsync()).ShouldBe(0);
    }

    /// <summary>The credit call id of an intent is fixed at insert: neither the app role nor the owner may change it.</summary>
    [Fact]
    public async Task TransferIntent_CreditCallId_IsImmutableAfterInsert()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        (await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken)).IsSuccess.ShouldBeTrue();
        var intent = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        intent.CreditCallId.ShouldNotBeNull();

        await using (var app = await TenantScope.BeginAsync(world.AppConnectionString, tenant.Org))
        {
            var appError = await app.CaptureErrorAsync(
                $"update public.ai_transfer_intent set credit_call_id = '{Guid.CreateVersion7():D}' where id = '{intent.Id:D}'");
            new[] { PostgresErrorCodes.InsufficientPrivilege, PostgresErrorCodes.CheckViolation }
                .ShouldContain(appError.SqlState);
        }

        await using (var owner = await TenantScope.BeginAsync(world.OwnerConnectionString, tenant.Org))
        {
            var ownerError = await owner.CaptureErrorAsync(
                $"update public.ai_transfer_intent set credit_call_id = '{Guid.CreateVersion7():D}' where id = '{intent.Id:D}'");
            ownerError.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }
    }

    /// <summary>
    /// A settlement that fails after the send leaves the intent unresolved and the hold open; the reaper records one
    /// call row carrying the opt-in and request hash, resolves the intent, refunds the hold, and a second pass adds
    /// nothing.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_SettlementFailsAfterSend_ReaperRecordsOnceAndResolvesIntent()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        var holdTokens = ((AiSpendTestWorld.Payload.Length / 4) + 1) + new HealingLlmOptions().ReservedOutputTokens;
        await world.FailInsertsAsync("healing_llm_call", "ai_spend_test_fail_call");

        await Should.ThrowAsync<DbException>(async () =>
            await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken));

        provider.Calls.ShouldBe(1);
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        var pending = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        pending.ResolvedAt.ShouldBeNull();
        pending.CallId.ShouldBeNull();
        (await world.OpenReserveCountAsync()).ShouldBe(1);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro - 2_000, 2_000L));

        await world.DropTriggerAsync("healing_llm_call", "ai_spend_test_fail_call");
        world.Clock.Now = DateTimeOffset.UtcNow.AddHours(1);
        await world.RunReaperAsync();

        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        row.Attempt.ShouldBe(1);
        row.Tokens.ShouldBe(holdTokens);
        row.Cost.ShouldBe(0.001m);
        row.CostMicro.ShouldBeNull();
        row.UnavailableReason.ShouldBe("outcome_unknown");
        row.OptinId.ShouldBe(tenant.OptInId);
        row.RequestHash.ShouldBe(pending.RequestHash);
        var resolved = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        resolved.ResolvedAt.ShouldNotBeNull();
        resolved.CallId.ShouldBe(row.Id);

        await using (var scope = await TenantScope.BeginAsync(world.AppConnectionString, tenant.Org))
        {
            (await scope.CaptureErrorAsync(
                $"update public.ai_transfer_intent set resolved_at = null, call_id = null where id = '{resolved.Id:D}'"))
                .SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);
        }

        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(2_000);
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
            .ShouldBe(RefundedKinds);

        await world.RunReaperAsync();

        (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        (await world.CreditEntriesAsync(tenant.Org)).Count.ShouldBe(3);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
    }

    /// <summary>
    /// When the pre-send intent insert fails, the provider is never called and the reserve and budget hold are
    /// released: no intent, no call row and no open hold remain.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_PreSendIntentInsertFails_ProviderNotInvokedAndHoldReleased()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        await world.FailInsertsAsync("ai_transfer_intent", "ai_spend_test_fail_intent");

        await Should.ThrowAsync<DbException>(async () =>
            await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken));

        provider.Calls.ShouldBe(0);
        (await world.IntentsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(0);
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).OrderBy(kind => kind)
            .ShouldBe(RefundedKinds);
    }

    /// <summary>Two concurrent reaper passes over one unresolved intent record one call row, one refund and leave no open reserve.</summary>
    [Fact]
    public async Task InvokeAsync_TwoConcurrentReaperPassesOverOneUnresolvedIntent_SettleOnce()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        await world.FailInsertsAsync("healing_llm_call", "ai_spend_test_fail_call");

        await Should.ThrowAsync<DbException>(async () =>
            await world.InvokeAsync(tenant, cancellationToken: TestContext.Current.CancellationToken));

        await world.DropTriggerAsync("healing_llm_call", "ai_spend_test_fail_call");
        world.Clock.Now = DateTimeOffset.UtcNow.AddHours(1);
        await Task.WhenAll(world.RunReaperAsync(), world.RunReaperAsync());

        var row = (await world.CallsAsync(tenant.Org)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        var intent = (await world.IntentsAsync(tenant.Org)).ShouldHaveSingleItem();
        intent.ResolvedAt.ShouldNotBeNull();
        intent.CallId.ShouldBe(row.Id);
        var entries = await world.CreditEntriesAsync(tenant.Org);
        entries.Count(entry => entry.Kind == "refund").ShouldBe(1);
        entries.Count.ShouldBe(3);
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(2_000);
    }

    /// <summary>An intent naming an incident that does not exist refuses before the send and leaves no hold.</summary>
    [Fact]
    public async Task InvokeAsync_UnknownIncidentId_RefusesBeforeSendAndLeavesNoHold()
    {
        var provider = new DelegateProvider((_, _, _) =>
            Task.FromResult(new HealingLlmResult(HealingLlmStatuses.Ok, AiSpendTestWorld.Answer, 10, 0.0005m)));
        await using var world = await AiSpendTestWorld.StartAsync(_fixture, adapter: provider);
        var tenant = world.Primary;
        var request = AiSpendTestWorld.Request(tenant.Project) with
        {
            Purpose = HealingLlmPurposes.TriageHypothesis,
            IncidentId = Guid.CreateVersion7(),
        };

        await Should.ThrowAsync<DbException>(async () =>
            await world.InvokeAsync(tenant, request, TestContext.Current.CancellationToken));

        provider.Calls.ShouldBe(0);
        (await world.IntentsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.CallsAsync(tenant.Org)).ShouldBeEmpty();
        (await world.OpenReserveCountAsync()).ShouldBe(0);
        (await world.AccountAsync(tenant.Org)).ShouldBe((AiSpendTestWorld.DefaultGrantMicro, 0L));
        (await world.BudgetUsageAsync(tenant.Project)).ShouldBe((0m, 0));
        (await world.SpendMicroAsync(await world.TodayAsync())).ShouldBe(0);
        (await world.CreditEntriesAsync(tenant.Org)).Select(entry => entry.Kind).Order(StringComparer.Ordinal)
            .ShouldBe(RefundedKinds);
    }
}
