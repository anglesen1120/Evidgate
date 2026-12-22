using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingLlmGatewayTests
{
    private const string CreditOk = """{"checklist":["open the cart"]}""";

    private static readonly long CreditEstimateMicro =
        Math.Max(1, CreditMath.ToMicro(new HealingLlmOptions().ReservedCostPerCall));

    private static readonly long CreditReserveMicro = HealingLlmRequestRules.MaxAttempts * CreditEstimateMicro;

    /// <summary>A well-formed call succeeds when the tenant has credit; without it the refusal writes nothing.</summary>
    [Fact]
    public async Task InvokeHealingLlm_CreditForOneAttemptOnly_RefusesAndLeavesBudgetAndTableUntouched()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m));
        await using var world = await StartAsync(
            services => services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)),
            creditMicro: CreditEstimateMicro);
        await SeedBudgetAsync(world, capCost: 1.0m, capTokens: 100_000, usedCost: 0m, usedTokens: 0);

        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Details.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.AiCreditExhausted);
        provider.Calls.ShouldBe(0);
        (await ReadCallsAsync(world)).ShouldBeEmpty();
        (await UsedAsync(world)).ShouldBe((0m, 0));
        var snapshot = await ReadCreditSnapshotAsync(world);
        AssertAccountIsFold(snapshot);
        snapshot.BalanceMicro.ShouldBe(CreditEstimateMicro);
        snapshot.Entries.Count(entry => entry.Kind == "grant").ShouldBe(1);
        snapshot.Entries.ShouldAllBe(entry => entry.Kind == "grant");

        // The positive control: the same tenant once the account covers the reserve places the call.
        var enough = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m));
        await using var funded = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(enough)));
        var invocation = await InvokeAsync(funded, AuthoringRequest(funded.Project));
        invocation.CallId.ShouldNotBe(Guid.Empty);
        enough.Calls.ShouldBe(1);
        (await ReadCallsAsync(funded)).ShouldHaveSingleItem();
    }

    /// <summary>An organization without a credit account is refused before the provider is reached.</summary>
    [Fact]
    public async Task InvokeHealingLlm_NoCreditAccount_RefusesAndPlacesNoCall()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m));
        await using var world = await StartAsync(
            services => services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)),
            creditMicro: null);
        await SeedBudgetAsync(world, capCost: 1.0m, capTokens: 100_000, usedCost: 0m, usedTokens: 0);

        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Details.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.AiCreditExhausted);
        provider.Calls.ShouldBe(0);
        (await ReadCallsAsync(world)).ShouldBeEmpty();
        (await UsedAsync(world)).ShouldBe((0m, 0));
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.HasAccount.ShouldBeFalse();
        snapshot.Entries.ShouldBeEmpty();
    }

    /// <summary>One accepted call writes one reserve, one consume and one consume ledger row tied to the call row.</summary>
    [Fact]
    public async Task InvokeHealingLlm_Accepted_CreditsOneReserveOneConsumeAndTheCallRowTakesTheCallId()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));

        var invocation = await InvokeAsync(world, AuthoringRequest(world.Project));

        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.Count(entry => entry.Kind == "reserve").ShouldBe(1);
        var consume = snapshot.Entries.Single(entry => entry.Kind == "consume");
        consume.AmountMicro.ShouldBe(CreditMath.ToMicro(0.01m));
        consume.CallId.ShouldBe(invocation.CallId);
        snapshot.Ledger.Count(row => row.Unit == AiCreditWriter.LedgerUnit(CreditEntryKind.Consume)).ShouldBe(1);
        (await ReadCallsAsync(world)).ShouldHaveSingleItem().Id.ShouldBe(invocation.CallId);
        AssertAccountIsFold(snapshot);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro - CreditMath.ToMicro(0.01m));
        snapshot.ReservedMicro.ShouldBe(0);

        var before = snapshot;
        await using (var services = world.Provider.CreateAsyncScope())
        {
            var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
            await using var scope = await scopes.BeginAsync(
                world.Org, world.Project, readOnlyTransaction: false, TestContext.Current.CancellationToken);
            var meter = services.ServiceProvider.GetRequiredService<IAiCreditMeter>();
            var replayed = await meter.SettleAsync(
                world.Org,
                invocation.CallId,
                CreditReserveMicro,
                CreditMath.ToMicro(0.01m),
                CreditMath.ToMicro(0.01m),
                TestContext.Current.CancellationToken);
            replayed.ShouldBeTrue();
            await scope.CommitAsync(TestContext.Current.CancellationToken);
        }

        var after = await ReadCreditSnapshotAsync(world);
        after.Entries.Count.ShouldBe(before.Entries.Count);
        after.Ledger.Count.ShouldBe(before.Ledger.Count);
        after.BalanceMicro.ShouldBe(before.BalanceMicro);
        after.ReservedMicro.ShouldBe(before.ReservedMicro);
    }

    /// <summary>
    /// Fifty callers race for credit that covers exactly ten reserves while the first ten providers are still held:
    /// ten reach the provider, forty are refused with no credit, and the account never goes negative.
    /// </summary>
    [Fact]
    public async Task InvokeHealingLlm_FiftyConcurrentCalls_CreditForTen_LetsExactlyTenThrough()
    {
        var provider = new GatedCreditProvider(CreditReserveMicro / 1_000_000m);
        await using var world = await StartAsync(
            services => services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)),
            creditMicro: 10 * CreditReserveMicro);
        var refused = 0;
        var fortyRefused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var calls = Enumerable.Range(0, 50).Select(_ => Task.Run(async () =>
        {
            var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);
            if (!result.IsSuccess && Interlocked.Increment(ref refused) == 40)
            {
                fortyRefused.TrySetResult(true);
            }

            return result;
        })).ToArray();

        await Task.WhenAll(provider.TenReached, fortyRefused.Task)
            .WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        provider.Open();
        var results = await Task.WhenAll(calls)
            .WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        results.Count(result => result.IsSuccess).ShouldBe(10);
        results.Where(result => !result.IsSuccess)
            .ShouldAllBe(result => result.Error!.Details!.Single().Reason == HealingLlmRefusals.AiCreditExhausted);
        provider.Reached.ShouldBe(10);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.HasAccount.ShouldBeTrue();
        snapshot.BalanceMicro.ShouldBeGreaterThanOrEqualTo(0);
        snapshot.ReservedMicro.ShouldBeGreaterThanOrEqualTo(0);
        snapshot.BalanceMicro.ShouldBe(0);
        snapshot.ReservedMicro.ShouldBe(0);
        snapshot.Entries.Count(entry => entry.Kind == "reserve").ShouldBe(10);
        snapshot.Entries.Count(entry => entry.Kind == "consume").ShouldBe(10);
        snapshot.Entries.Count(entry => entry.Kind == "refund").ShouldBe(0);
        snapshot.Ledger.Count(row => row.Unit == AiCreditWriter.LedgerUnit(CreditEntryKind.Consume)).ShouldBe(10);
        AssertAccountIsFold(snapshot);
        (await ReadCallsAsync(world)).Count.ShouldBe(10);
    }

    /// <summary>An error result, a timeout result and a thrown provider call are all refunded whole.</summary>
    [Theory]
    [InlineData("error")]
    [InlineData("timeout")]
    [InlineData("throw")]
    public async Task InvokeHealingLlm_ProviderFailure_RefundsTheWholeReserve(string failure)
    {
        var provider = new StubProvider(_ => failure switch
        {
            "throw" => throw new InvalidOperationException("provider exploded"),
            "timeout" => new HealingLlmResult(HealingLlmStatuses.Timeout, null, 0, 0m),
            _ => new HealingLlmResult(HealingLlmStatuses.Error, null, 0, 0m),
        });
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        await SeedBudgetAsync(world, capCost: 1.0m, capTokens: 100_000, usedCost: 0m, usedTokens: 0);

        if (failure == "throw")
        {
            await Should.ThrowAsync<InvalidOperationException>(
                () => InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken));
        }
        else
        {
            var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);
            result.IsSuccess.ShouldBeTrue(result.Error?.Message);
            result.Value!.Result.Status.ShouldBe(failure == "timeout" ? HealingLlmStatuses.Timeout : HealingLlmStatuses.Error);
        }

        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.Count(entry => entry.Kind == "reserve").ShouldBe(1);
        snapshot.Entries.ShouldContain(entry => entry.Kind == "refund" && entry.AmountMicro == CreditReserveMicro);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        snapshot.Ledger.Count(row => row.Unit == AiCreditWriter.LedgerUnit(CreditEntryKind.Refund)).ShouldBe(1);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
    }

    /// <summary>A caller cancellation after the send charges the tenant nothing and refunds the whole reserve.</summary>
    [Fact]
    public async Task InvokeHealingLlm_CallerCancelAfterSend_RefundsTheWholeReserve()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var canceling = new DelegateProvider(async ct =>
        {
            await cancel.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m);
        });
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(canceling)));

        await Should.ThrowAsync<OperationCanceledException>(
            () => InvokeRawAsync(world, AuthoringRequest(world.Project), cancel.Token));

        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        var refund = snapshot.Entries.Single(entry => entry.Kind == "refund");
        refund.AmountMicro.ShouldBe(CreditReserveMicro);
        refund.CallId.ShouldBe((await ReadCallsAsync(world)).Single().Id);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
        (await ReadCallsAsync(world)).Single().Status.ShouldBe(HealingLlmStatuses.Error);
    }

    /// <summary>A blocked leak and a provider that refuses before the send both refund the whole reserve.</summary>
    [Fact]
    public async Task InvokeHealingLlm_BlockedLeakAndNotSent_RefundTheReserve()
    {
        var report = new RedactionReport(RedactionRules.Version, [new("residual_credentials", "segment:1", 1)]);
        var blockedProvider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, 0.01m));
        await using var blockedWorld = await StartLeakWorldAsync(blockedProvider, new InjectedLeakPipeline(report, blocked: true));

        var blocked = await InvokeRawAsync(blockedWorld, AuthoringRequest(blockedWorld.Project), TestContext.Current.CancellationToken);
        blocked.IsSuccess.ShouldBeTrue(blocked.Error?.Message);
        blocked.Value!.Result.Status.ShouldBe(HealingLlmStatuses.BlockedLeak);
        var blockedCredit = await ReadCreditSnapshotAsync(blockedWorld);
        blockedCredit.Entries.ShouldContain(entry => entry.Kind == "refund" && entry.AmountMicro == CreditReserveMicro);
        blockedCredit.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        blockedCredit.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        AssertAccountIsFold(blockedCredit);

        var notSentProvider = new StubProvider(_ => throw new HealingLlmNotSentException("refused before the send"));
        await using var notSentWorld = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(notSentProvider)));
        var notSent = await InvokeRawAsync(notSentWorld, AuthoringRequest(notSentWorld.Project), TestContext.Current.CancellationToken);
        notSent.IsSuccess.ShouldBeTrue(notSent.Error?.Message);
        notSent.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Error);
        var notSentCredit = await ReadCreditSnapshotAsync(notSentWorld);
        notSentCredit.Entries.ShouldContain(entry => entry.Kind == "refund" && entry.AmountMicro == CreditReserveMicro);
        notSentCredit.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        notSentCredit.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        AssertAccountIsFold(notSentCredit);
    }

    /// <summary>Two schema-violating answers charge the tenant nothing and refund the single reserve.</summary>
    [Fact]
    public async Task InvokeHealingLlm_SchemaViolationRetry_ChargesNothingAndRefundsOnce()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(
            HealingLlmStatuses.Ok, """{"checklist":"not-an-array"}""", 12, 0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));

        var invocation = await InvokeAsync(world, AuthoringRequest(world.Project, ChecklistSchema));

        invocation.Result.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        provider.Calls.ShouldBe(2);
        var rows = await ReadCallsAsync(world);
        rows.Count.ShouldBe(2);
        rows[0].Id.ShouldNotBe(invocation.CallId);
        rows[1].Id.ShouldBe(invocation.CallId);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.Count(entry => entry.Kind == "reserve").ShouldBe(1);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        var refund = snapshot.Entries.Single(entry => entry.Kind == "refund");
        refund.AmountMicro.ShouldBe(CreditReserveMicro);
        refund.CallId.ShouldBe(invocation.CallId);
        snapshot.Ledger.Count(row => row.Unit == AiCreditWriter.LedgerUnit(CreditEntryKind.Consume)).ShouldBe(0);
        snapshot.Ledger.Count(row => row.Unit == AiCreditWriter.LedgerUnit(CreditEntryKind.Refund)).ShouldBe(1);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        AssertAccountIsFold(snapshot);
    }

    /// <summary>
    /// When the budget cannot hold the retry, the first attempt's row is final under the credit call id, the
    /// reserve is refunded whole because the attempt was a schema violation, and no second provider call is placed.
    /// </summary>
    [Fact]
    public async Task InvokeHealingLlm_RetryBudgetRefused_FirstAttemptIsFinalAndRefundsOnce()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(
            HealingLlmStatuses.Ok, """{"checklist":"not-an-array"}""", 12, 0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        // Room for the first hold and not for a second one once the first attempt's 12 tokens are counted.
        var holdTokens = ((Payload.Length + ChecklistSchema.Length) / 4) + 1 + new HealingLlmOptions().ReservedOutputTokens;
        await SeedBudgetAsync(world, capCost: 100m, capTokens: holdTokens + 5, usedCost: 0m, usedTokens: 0);

        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project, ChecklistSchema), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        provider.Calls.ShouldBe(1);
        var row = (await ReadCallsAsync(world)).Single();
        row.Id.ShouldBe(result.Value.CallId);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.Count(entry => entry.Kind == "reserve").ShouldBe(1);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        var refund = snapshot.Entries.Single(entry => entry.Kind == "refund");
        refund.AmountMicro.ShouldBe(CreditReserveMicro);
        refund.CallId.ShouldBe(result.Value.CallId);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        AssertAccountIsFold(snapshot);
    }

    /// <summary>
    /// The retry's hold fails in the database after the first attempt was recorded: the attempt row, its usage and the
    /// refund still commit, and no second provider call is placed.
    /// </summary>
    [Fact]
    public async Task InvokeHealingLlm_RetryHoldStatementFails_FirstAttemptStillCommits()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(
            HealingLlmStatuses.Ok, """{"checklist":"not-an-array"}""", 12, 0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000, usedCost: 0m, usedTokens: 0);
        var database = await _fixture.SharedDatabaseAsync();

        // Only a hold on a row that already counts usage raises: the first hold and both settlements pass.
        var name = $"fail_retry_hold_{world.Org:N}";
        await _fixture.ExecuteAsync(
            database,
            $"""
            create function public.{name}() returns trigger language plpgsql as
              $$ begin raise exception 'retry hold refused by the test'; end $$;
            create trigger {name} before update on public.healing_llm_budget
              for each row when (new.org_id = '{world.Org:D}' and old.used_tokens > 0 and new.used_tokens > old.used_tokens)
              execute function public.{name}();
            """);

        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project, ChecklistSchema), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        provider.Calls.ShouldBe(1);
        (await ReadCallsAsync(world)).ShouldHaveSingleItem().Id.ShouldBe(result.Value.CallId);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        var refund = snapshot.Entries.Single(entry => entry.Kind == "refund");
        refund.AmountMicro.ShouldBe(CreditReserveMicro);
        refund.CallId.ShouldBe(result.Value.CallId);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        AssertAccountIsFold(snapshot);
    }

    /// <summary>Repeated provider timeouts refund the credit each time, while the budget keeps the estimate charged.</summary>
    [Fact]
    public async Task InvokeHealingLlm_RepeatedTimeouts_RefundCreditButStopAtBudgetCap()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Timeout, null, 0, 0m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        var holdTokens = ((Payload.Length / 4) + 1) + new HealingLlmOptions().ReservedOutputTokens;
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 2 * holdTokens, usedCost: 0m, usedTokens: 0);

        var first = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);
        var second = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);
        var third = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        first.IsSuccess.ShouldBeTrue(first.Error?.Message);
        second.IsSuccess.ShouldBeTrue(second.Error?.Message);
        first.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Timeout);
        second.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Timeout);
        third.IsSuccess.ShouldBeFalse();
        third.Error!.Details.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.BudgetExceeded);
        provider.Calls.ShouldBe(2);
        (await UsedAsync(world)).ShouldBe((2 * 0.05m, 2 * holdTokens));
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.Count(entry => entry.Kind == "reserve").ShouldBe(2);
        snapshot.Entries.Count(entry => entry.Kind == "refund").ShouldBe(2);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
    }

    private static async Task<Result<HealingLlmInvocation>> InvokeRawAsync(
        World world,
        HealingLlmRequest request,
        CancellationToken cancellationToken)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<HealingLlmGateway>();
        return await gateway.InvokeAsync(world.Org, request, cancellationToken);
    }

    private async Task SeedBudgetAsync(
        World world,
        decimal capCost,
        int capTokens,
        decimal usedCost,
        int usedTokens)
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var seed = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database));
        await seed.ExecuteAsync(
            """
            insert into public.healing_llm_budget
                (id, org_id, project_id, period, period_start, period_cap_cost, period_cap_tokens,
                 used_cost, used_tokens)
            values
                (@id, @org_id, @project_id, 'daily', (now() at time zone 'utc')::date, @cap_cost, @cap_tokens,
                 @used_cost, @used_tokens)
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", world.Org),
            ("project_id", world.Project),
            ("cap_cost", capCost),
            ("cap_tokens", capTokens),
            ("used_cost", usedCost),
            ("used_tokens", usedTokens));
        await seed.CommitAsync();
    }

    private async Task<(decimal Cost, int Tokens)> UsedAsync(World world)
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(database));
        var cost = await scope.ScalarAsync<decimal>(
            "select used_cost from public.healing_llm_budget where project_id = @project_id",
            ("project_id", world.Project));
        var tokens = await scope.ScalarAsync<int>(
            "select used_tokens from public.healing_llm_budget where project_id = @project_id",
            ("project_id", world.Project));
        return (cost, tokens);
    }

    private sealed class DelegateProvider(Func<CancellationToken, Task<HealingLlmResult>> call) : IHealingLlmProvider
    {
        public Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken) =>
            call(cancellationToken);
    }

    private sealed class GatedCreditProvider(decimal cost) : IHealingLlmProvider
    {
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _tenReached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _reached;
        internal int Reached => Volatile.Read(ref _reached);
#pragma warning disable VSTHRD003 // The completion source is completed by this provider in the test's flow.
        internal Task TenReached => _tenReached.Task;
#pragma warning restore VSTHRD003
        internal void Open() => _release.TrySetResult(true);
        public async Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken)
        {
            var reached = Interlocked.Increment(ref _reached);
            if (reached >= 10)
            {
                _tenReached.TrySetResult(true);
            }

            await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return new HealingLlmResult(HealingLlmStatuses.Ok, CreditOk, 12, cost);
        }
    }
}
