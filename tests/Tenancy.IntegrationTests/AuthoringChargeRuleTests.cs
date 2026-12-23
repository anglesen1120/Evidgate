using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The authoring charge rule against a real PostgreSQL: the caller's own <see cref="AuthoringLlmCall.Accepts"/>
/// refusal and an unstorable lone surrogate are schema violations (one retry, tenant pays nothing, platform cost
/// counted); a switch turned off while the provider answered still returns the content but charges the tenant
/// nothing; accepted content still bills the tenant as before.
/// </summary>
public sealed partial class HealingLlmGatewayTests
{
    /// <summary>A caller refusing the answer is a schema violation: one retry, nothing consumed, platform counted.</summary>
    [Fact]
    public async Task AuthoringCall_CallerAcceptsRefuses_RetriesOnceAndPlatformBearsBothAttempts()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOkForCharge, 12, 0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));

        await using var services = world.Provider.CreateAsyncScope();
        var seam = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();
        var call = new AuthoringLlmCall(
            world.Project,
            Model,
            PromptVersion,
            "Return a checklist of actions for the inputs.",
            [new AuthoringLlmInput("checklist_item:1", "open the cart")],
            AuthoringOutputSchema.ChecklistV1)
        {
            Accepts = _ => false,
        };

        var reply = await seam.InvokeAsync(world.Org, call, TestContext.Current.CancellationToken);

        reply.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        reply.Content.ShouldBeNull();
        provider.Calls.ShouldBe(2);
        (await ReadCallsAsync(world)).Count.ShouldBe(2);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        snapshot.Entries.ShouldContain(entry => entry.Kind == "refund");
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
        (await PlatformMicroAsync(world)).ShouldBe(CreditMath.ToMicro(0.02m));
    }

    /// <summary>The probe answers as the send would: what is masked, and what a translation must keep.</summary>
    [Theory]
    [InlineData("step 1 data: 0912345678", true)]
    [InlineData("step 1 data: qa@example.com", true)]
    [InlineData("title: Type value=\"abc123\" in the box", true)]
    [InlineData("title: Pay 42 at https://shop.example/cart with {{count}} and \"cart_total\" <now> & later", false)]
    [InlineData("title: Kiểm tra tổng tiền là 1.000.000 đồng", false)]
    public async Task AuthoringProbe_WouldMask_AnswersAsTheSendWould(string text, bool expected)
    {
        await using var world = await StartAsync(_ => { });
        await using var services = world.Provider.CreateAsyncScope();

        services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>().WouldMask(text).ShouldBe(expected);
    }

    /// <summary>
    /// The seam's redaction is the egress pipeline's: an email is masked in the returned text; a percent-encoded email
    /// survives the first pass, so the residual scan refuses the payload and blocks it.
    /// </summary>
    [Fact]
    public async Task AuthoringRedact_MasksEmail_AndBlocksPercentEncodedEmail()
    {
        await using var world = await StartAsync(_ => { });
        await using var services = world.Provider.CreateAsyncScope();
        var seam = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();

        var email = seam.Redact("contact qa@example.com now");

        email.Blocked.ShouldBeFalse();
        email.Text.ShouldBe("contact [redacted:email] now");
        email.ToString().ShouldNotContain("qa@example.com");
        seam.RedactionVersion.ShouldBe(RedactionRules.Version);

        var encoded = seam.Redact("contact qa%40example.com now");

        encoded.Blocked.ShouldBeTrue();
        encoded.Text.ShouldBeEmpty();
    }

    /// <summary>Text too large to send once escaped is not a masked value, and the probe does not throw.</summary>
    [Fact]
    public async Task AuthoringProbe_WouldMask_TextTooLargeToSend_IsNotReportedMasked()
    {
        await using var world = await StartAsync(_ => { });
        await using var services = world.Provider.CreateAsyncScope();

        services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>()
            .WouldMask(new string('\u3008', 200_000)).ShouldBeFalse();
    }

    /// <summary>An escaped lone surrogate is unstorable, refused before the schema, and leaves no open hold.</summary>
    [Fact]
    public async Task AuthoringCall_LoneSurrogate_IsSchemaViolationAndNotPending()
    {
        var provider = new StubProvider(
            _ => new HealingLlmResult(
                HealingLlmStatuses.Ok,
                """{"items":[{"title":"\ud800","requirement_refs":[]}]}""",
                12,
                0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        var callId = Guid.CreateVersion7();

        await using var services = world.Provider.CreateAsyncScope();
        var seam = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();
        var call = new AuthoringLlmCall(
            world.Project,
            Model,
            PromptVersion,
            "Return a checklist of actions for the inputs.",
            [new AuthoringLlmInput("checklist_item:1", "open the cart")],
            AuthoringOutputSchema.ChecklistV1)
        {
            CallId = callId,
        };

        var reply = await seam.InvokeAsync(world.Org, call, TestContext.Current.CancellationToken);

        reply.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        reply.Content.ShouldBeNull();
        provider.Calls.ShouldBe(2);
        var state = await FindCallRecordAsync(world, callId);
        state.Exists.ShouldBeTrue();
        state.Pending.ShouldBeFalse();
        state.ConsumedMicro.ShouldBe(0);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
        (await PlatformMicroAsync(world)).ShouldBe(CreditMath.ToMicro(0.02m));
    }

    /// <summary>The switch turns off while the provider answers: content returned, tenant charged nothing.</summary>
    [Fact]
    public async Task AuthoringCall_SwitchTurnsOffWhileProviderAnswers_ReturnsContentAndTenantPaysNothing()
    {
        World? world = null;
        var provider = new DelegateProvider(async _ =>
        {
            await DisableTenantHealingAsync(world!).ConfigureAwait(false);
            return new HealingLlmResult(HealingLlmStatuses.Ok, CreditOkForCharge, 12, 0.01m);
        });
        world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));

        var result = await InvokeRawAsync(
            world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        result.Value.Result.Content.ShouldBe(CreditOkForCharge);
        var snapshot = await ReadCreditSnapshotAsync(world);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        snapshot.Entries.ShouldContain(entry => entry.Kind == "refund");
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
        (await PlatformMicroAsync(world)).ShouldBe(CreditMath.ToMicro(0.01m));
        var record = await FindCallRecordAsync(world, result.Value.CallId);
        record.Exists.ShouldBeTrue();
        record.Pending.ShouldBeFalse();
        record.ConsumedMicro.ShouldBe(0);
    }

    /// <summary>An accepted answer by a caller's check still bills the tenant's credit as before.</summary>
    [Fact]
    public async Task AuthoringCall_AcceptsTrue_TenantPaysAsBefore()
    {
        var provider = new StubProvider(_ => new HealingLlmResult(HealingLlmStatuses.Ok, CreditOkForCharge, 12, 0.01m));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));

        await using var services = world.Provider.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<HealingLlmGateway>();
        var result = await gateway.InvokeAsync(
            world.Org,
            AuthoringRequest(world.Project),
            TestContext.Current.CancellationToken,
            accepts: _ => true);

        result.IsSuccess.ShouldBeTrue(result.Error?.Message);
        result.Value!.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        var snapshot = await ReadCreditSnapshotAsync(world);
        var consume = snapshot.Entries.Single(entry => entry.Kind == "consume");
        consume.AmountMicro.ShouldBe(CreditMath.ToMicro(0.01m));
        consume.CallId.ShouldBe(result.Value.CallId);
        snapshot.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro - CreditMath.ToMicro(0.01m));
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
        var record = await FindCallRecordAsync(world, result.Value.CallId);
        record.Pending.ShouldBeFalse();
        record.ConsumedMicro.ShouldBe(CreditMath.ToMicro(0.01m));
    }

    private const string CreditOkForCharge = """{"items":[{"title":"Open the cart","requirement_refs":[]}]}""";

    private static async Task<AuthoringLlmCallRecord> FindCallRecordAsync(World world, Guid callId)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var seam = services.ServiceProvider.GetRequiredService<IAuthoringLlmGateway>();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(
            world.Org,
            world.Project,
            readOnlyTransaction: true,
            TestContext.Current.CancellationToken);
        return await seam.FindCallAsync(world.Org, callId, TestContext.Current.CancellationToken);
    }

    private async Task DisableTenantHealingAsync(World world)
    {
        var database = await _fixture.SharedDatabaseAsync();
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(database), world.Org);
        await scope.ExecuteAsync(
            """
            insert into public.healing_switch (id, scope, org_id, project_id, mode, reason, set_by, at)
            values (@id, 'tenant', @org_id, null, 'disabled', null, @set_by, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", world.Org),
            ("set_by", Guid.CreateVersion7()));
        await scope.CommitAsync();
    }

    private static async Task<long> PlatformMicroAsync(World world)
    {
        await using var services = world.Provider.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(
            world.Org,
            world.Project,
            readOnlyTransaction: true,
            TestContext.Current.CancellationToken);
        var db = services.ServiceProvider.GetRequiredService<ITenantDb>();
        var rows = await db.QueryAsync<PlatformEntryRow>(
            """select coalesce(platform_micro, 0) as "PlatformMicro" from public.ai_credit_entry""",
            null,
            TestContext.Current.CancellationToken);
        return rows.Sum(row => row.PlatformMicro);
    }

    private sealed record PlatformEntryRow(long PlatformMicro);
}

/// <summary>The single charge table is the one authority for who pays for each authoring outcome.</summary>
public sealed class AuthoringChargeRuleTableTests
{
    [Fact]
    public void Table_CoversEveryOutcome_WithTheContractPayers()
    {
        var table = AuthoringChargeRule.Rows.ToDictionary(row => row.Key, row => row.Value);
        table.Count.ShouldBe(Enum.GetValues<AuthoringOutcome>().Length);
        table.ShouldBe(new Dictionary<AuthoringOutcome, AuthoringPayer>
        {
            [AuthoringOutcome.Written] = AuthoringPayer.Tenant,
            [AuthoringOutcome.Unusable] = AuthoringPayer.Platform,
            [AuthoringOutcome.SwitchedOff] = AuthoringPayer.Platform,
            [AuthoringOutcome.ConsentRevoked] = AuthoringPayer.Tenant,
            [AuthoringOutcome.TargetsChanged] = AuthoringPayer.Tenant,
            [AuthoringOutcome.WriteRefused] = AuthoringPayer.Tenant,
            [AuthoringOutcome.Canceled] = AuthoringPayer.Tenant,
        });
    }
}
