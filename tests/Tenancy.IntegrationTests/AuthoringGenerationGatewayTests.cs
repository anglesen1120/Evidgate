using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The authoring seam against a real PostgreSQL: the preflight guards, the gateway's own opt-in, kill switch and
/// credit enforcement at send time, the schema-violating retry and the credit the call consumed. Every case counts
/// sends through a spy adapter, so a call that should not be placed is proven unreachable rather than inferred.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringGenerationGatewayTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AuthoringGenerationGatewayTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task InvokeAsync_OkCall_SendsOnceAndRecordsCostAndCallId()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        reply.Status.ShouldBe(HealingLlmStatuses.Ok);
        reply.Content.ShouldBe(AuthoringSpyProvider.ValidAnswer);
        reply.Refusal.ShouldBeNull();
        reply.RefusalReason.ShouldBeNull();
        spy.Calls.ShouldBe(1);
        reply.CallId.ShouldNotBeNull();
        reply.CostMicro.ShouldBe(10_000);

        var row = await world.FindCallAsync(reply.CallId!.Value);
        row.ShouldNotBeNull();
        row.Status.ShouldBe(HealingLlmStatuses.Ok);
        row.Purpose.ShouldBe(HealingLlmPurposes.AuthoringGeneration);
        row.ProjectId.ShouldBe(world.Project);

        spy.Payloads.ShouldHaveSingleItem().ShouldContain("Open the cart");
    }

    [Fact]
    public async Task Preflight_WithOptInSwitchAndCredit_AllowsTheCall()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);

        (await world.CheckAccessAsync()).ShouldBeNull();
        (await world.HasCreditAsync()).ShouldBeTrue();
        spy.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_NoOptIn_RefusesWithoutProviderCall()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy, seedOptIn: false);

        (await world.CheckAccessAsync()).ShouldBe(AuthoringLlmRefusal.NotOptedIn);
        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Status.ShouldBeNull();
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.NotOptedIn);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.ProviderNotApproved);
        reply.CallId.ShouldBeNull();
        reply.CostMicro.ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_KillSwitchDisabled_RefusesWithoutProviderCall()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        await world.SeedSwitchAsync("disabled");

        (await world.CheckAccessAsync()).ShouldBe(AuthoringLlmRefusal.KillSwitch);
        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.HealingDisabled);
        reply.CallId.ShouldBeNull();
        (await world.ReadCallsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Preflight_KillSwitchWinsOverMissingOptIn()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy, seedOptIn: false);
        await world.SeedSwitchAsync("disabled");

        (await world.CheckAccessAsync()).ShouldBe(AuthoringLlmRefusal.KillSwitch);
        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        reply.Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.HealingDisabled);
        spy.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_NoCredit_RefusesWithoutProviderCall()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy, grantMicro: null);

        (await world.HasCreditAsync()).ShouldBeFalse();
        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.CreditExhausted);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.AiCreditExhausted);
        reply.CallId.ShouldBeNull();
        reply.CostMicro.ShouldBe(0);
        (await world.ReadCallsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task InvokeAsync_ProviderNone_RefusesWithoutProviderCall()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(
            _fixture,
            spy,
            provider: HealingProviderSelection.None,
            environmentName: Environments.Production);

        (await world.CheckAccessAsync()).ShouldBe(AuthoringLlmRefusal.ProviderDisabled);
        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.ProviderDisabled);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.ProviderDisabled);
        reply.CallId.ShouldBeNull();
        (await world.ReadCallsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task InvokeAsync_OptInRevokedAfterPreflight_RefusesAtSendTime()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        (await world.CheckAccessAsync()).ShouldBeNull();
        await world.RevokeOptInAsync();

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.NotOptedIn);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.ProviderNotApproved);
        reply.CallId.ShouldBeNull();
    }

    [Fact]
    public async Task InvokeAsync_KillSwitchAfterPreflight_RefusesAtSendTime()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        (await world.CheckAccessAsync()).ShouldBeNull();
        await world.SeedSwitchAsync("disabled");

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.KillSwitch);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.HealingDisabled);
    }

    [Fact]
    public async Task InvokeAsync_SchemaViolatingAnswer_RetriesOnceThenReportsViolation()
    {
        var spy = new AuthoringSpyProvider((_, _) => new HealingLlmResult(HealingLlmStatuses.Ok, """{"items":[]}""", 12, 0.01m));
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(2);
        reply.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        reply.Content.ShouldBeNull();
        reply.Refusal.ShouldBeNull();
        reply.CallId.ShouldNotBeNull();
        reply.CostMicro.ShouldBe(20_000);

        var rows = await world.ReadCallsAsync();
        rows.Count.ShouldBe(2);
        rows.ShouldAllBe(row => row.Status == HealingLlmStatuses.SchemaViolation);
        rows.ShouldContain(row => row.Id == reply.CallId);

        // The owner decision keeps gateway billing: both attempts fold into one consume of the reserve, with no
        // refund and no hold left open.
        var entries = await world.ReadCreditEntriesAsync();
        var consumes = entries.Where(entry => entry.Kind == "consume").ToList();
        consumes.Count.ShouldBe(1);
        consumes[0].CallId.ShouldBe(reply.CallId);
        consumes[0].AmountMicro.ShouldBe(reply.CostMicro);
        entries.ShouldNotContain(entry => entry.Kind == "refund");
        entries.Count(entry => entry.Kind == "reserve").ShouldBe(1);
        var settled = entries.Where(entry => entry.Kind is "consume" or "refund").Select(entry => entry.CallId).ToHashSet();
        entries.Where(entry => entry.Kind == "reserve").ShouldAllBe(entry => entry.CallId.HasValue && settled.Contains(entry.CallId.Value));
        (await world.ReservedMicroAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_Timeout_ReportsStatusWithNoConsumedCredit()
    {
        var spy = new AuthoringSpyProvider((_, _) => new HealingLlmResult(HealingLlmStatuses.Timeout, null, 0, 0m));
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(1);
        reply.Status.ShouldBe(HealingLlmStatuses.Timeout);
        reply.Content.ShouldBeNull();
        reply.CallId.ShouldNotBeNull();
        reply.CostMicro.ShouldBe(0);
        (await world.FindCallAsync(reply.CallId!.Value)).ShouldNotBeNull().Status.ShouldBe(HealingLlmStatuses.Timeout);
    }

    [Fact]
    public async Task InvokeAsync_OptInRevokedDuringRetry_ReportsBlockedNoOptinWithFirstAttemptCost()
    {
        AuthoringSeamWorld? started = null;
        Guid optinId = default;
        var spy = new AuthoringSpyProvider(
            (_, attempt) => new HealingLlmResult(HealingLlmStatuses.Ok, """{"items":[]}""", 12, 0.01m),
            async (_, attempt) =>
            {
                if (attempt == 1)
                {
                    await started!.RevokeOptInAsync(optinId);
                }
            });
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy, onStarted: created =>
        {
            started = created;
            optinId = created.OptInId;
        });

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(1);
        reply.Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        reply.Content.ShouldBeNull();
        reply.CallId.ShouldNotBeNull();
        reply.CostMicro.ShouldBe(10_000);
        var rows = await world.ReadCallsAsync();
        rows.Count.ShouldBe(2);
        rows.ShouldContain(row => row.Id == reply.CallId && row.Attempt == 2);
    }

    [Fact]
    public async Task InvokeAsync_TooManyInputs_RefusesBeforeProvider()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        var inputs = Enumerable.Range(0, AuthoringLlmLimits.MaxInputs + 1)
            .Select(index => new AuthoringLlmInput($"n{index}", "text"))
            .ToArray();

        var call = AuthoringSeamWorld.ChecklistCall(world.Project) with { Inputs = inputs };

        await Should.ThrowAsync<ArgumentException>(() => world.InvokeAsync(call));
        spy.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_InputOverTheLimit_RefusesBeforeProvider()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        // Each input is under half the budget on its own; only the sum crosses it.
        var half = AuthoringLlmLimits.MaxTotalChars / 2;
        var inputs = new[]
        {
            new AuthoringLlmInput("n1", new string('x', half + 1)),
            new AuthoringLlmInput("n2", new string('x', half)),
        };
        var call = AuthoringSeamWorld.ChecklistCall(world.Project) with { Inputs = inputs };

        await Should.ThrowAsync<ArgumentException>(() => world.InvokeAsync(call));
        spy.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_EmptyInputs_PlacesCallWithPreambleOnlyEnvelope()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        var call = AuthoringSeamWorld.ChecklistCall(world.Project) with { Inputs = [] };

        var reply = await world.InvokeAsync(call);

        reply.Status.ShouldBe(HealingLlmStatuses.Ok);
        spy.Calls.ShouldBe(1);
        spy.Payloads.ShouldHaveSingleItem().ShouldStartWith(AuthoringSeamWorld.Instructions);
    }

    [Fact]
    public async Task InvokeAsync_CancelledToken_PropagatesAndSendsNothing()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(
            () => world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"), cancelled.Token));

        spy.Calls.ShouldBe(0);
    }

    [Fact]
    public async Task InvokeAsync_DailyBudgetExhausted_RefusesWithoutProviderCall()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(_fixture, spy);
        await world.SeedExhaustedBudgetAsync();
        (await world.CheckAccessAsync()).ShouldBeNull();

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.BudgetExceeded);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.BudgetExceeded);
        reply.CallId.ShouldBeNull();
        (await world.ReadCallsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task InvokeAsync_BudgetNotProvisioned_MapsToOtherWithTheGatewayReason()
    {
        var spy = new AuthoringSpyProvider();
        await using var world = await AuthoringSeamWorld.StartAsync(
            _fixture,
            spy,
            provider: HealingProviderSelection.Http,
            environmentName: Environments.Production,
            baseAddress: "https://llm.example.test/");

        var reply = await world.InvokeAsync(AuthoringSeamWorld.ChecklistCall(world.Project, "Open the cart"));

        spy.Calls.ShouldBe(0);
        reply.Refusal.ShouldBe(AuthoringLlmRefusal.Other);
        reply.RefusalReason.ShouldBe(HealingLlmRefusals.BudgetNotProvisioned);
        reply.CallId.ShouldBeNull();
    }

    [Fact]
    public async Task Seam_ResolvesFromModuleAndTenancyComposition_LikeTheWorker()
    {
        await using var dataSource = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Database=unused;Username=evidgate_app");
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddEvidgateTenancy();
        services.AddHealingCreditSupport();
        services.AddHealingModule(
            HealingLlmTestConfiguration.Build(HealingProviderSelection.None),
            HealingLlmTestConfiguration.Host(Environments.Production));

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var seam = scope.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();

        (await seam.CheckAccessAsync(Guid.CreateVersion7(), TestContext.Current.CancellationToken))
            .ShouldBe(AuthoringLlmRefusal.ProviderDisabled);
    }
}

