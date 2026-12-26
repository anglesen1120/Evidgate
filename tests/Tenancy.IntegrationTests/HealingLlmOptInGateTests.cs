using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Secrets;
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
/// The tenant's two-person AI consent at the gateway: no healing payload reaches a provider without an active consent
/// for the configured destination, every sent attempt carries its proof and evidence row, and a revoked consent stops
/// the next call and a send that has not left yet.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class HealingLlmOptInGateTests
{
    private const string Payload = "Design the checkout checklist for jane.doe@example.com.";
    private const string MaskedMarker = "[redacted:email]";
    private const string Answer = """{"checklist":["open the cart"]}""";
    private const string Model = "healing-test-model";
    private const string PromptVersion = "v1";
    private const string Provider = HealingProviderSelection.Mock;
    private const string OtherProvider = "other.example.test";
    private const string ConfiguredHttpHost = "llm.example.test";

    private readonly PostgresTenancyFixture _fixture;

    public HealingLlmOptInGateTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    /// <summary>
    /// Without an active consent covering the project the call is refused before any budget or credit hold, the
    /// provider is not reached, one <c>blocked_no_optin</c> row with no report is written and one audit entry names
    /// the destination; budget, credit balance and ledger stay untouched.
    /// </summary>
    /// <param name="variant">The arrangement of the consent (or its absence).</param>
    [Theory]
    [InlineData("none")]
    [InlineData("requested")]
    [InlineData("rejected")]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("scope-another-project")]
    public async Task Invoke_NoActiveOptIn_RefusesWithoutSendOrSpend(string variant)
    {
        var provider = new SpyProvider();
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        if (variant != "none")
        {
            var state = variant == "scope-another-project" ? HealingOptInStates.Active : variant;
            var scope = variant == "scope-another-project"
                ? JsonSerializer.Serialize(new { projects = new[] { Guid.CreateVersion7() } })
                : HealingLlmOptInTestSupport.AllProjectsScope;
            await SeedOptInAsync(world, state, scope);
        }

        var before = await ReadCreditSnapshotAsync(world);
        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Code.ShouldBe(HealingLlmRefusals.ProviderNotApprovedCode);
        result.Error.Status.ShouldBe(403);
        result.Error.Retryable.ShouldBeFalse();
        result.Error.Details!.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.ProviderNotApproved);
        provider.Calls.ShouldBe(0);
        var row = (await ReadCallsAsync(world)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        row.Tokens.ShouldBe(0);
        row.Cost.ShouldBe(0m);
        row.ReportHash.ShouldBeNull();
        row.OptinId.ShouldBeNull();
        row.RequestHash.ShouldBeNull();
        (await ReadBudgetUsedAsync(world)).ShouldBe((0m, 0));
        var after = await ReadCreditSnapshotAsync(world);
        after.BalanceMicro.ShouldBe(before.BalanceMicro);
        after.ReservedMicro.ShouldBe(0);
        after.Entries.Count.ShouldBe(before.Entries.Count);
        after.Entries.ShouldAllBe(entry => entry.Kind == "grant");
        after.Ledger.ShouldHaveSingleItem().Unit.ShouldBe("micro_credit_grant");
        var audit = (await ReadOptInAuditsAsync(world)).ShouldHaveSingleItem();
        audit.Action.ShouldBe("healing_llm.blocked_no_optin");
        audit.ActorType.ShouldBe(AuditActorTypes.System);
        audit.ActorId.ShouldBe("system");
        audit.ObjectType.ShouldBe("healing_llm_call");
        audit.ObjectId.ShouldBe(row.Id.ToString("D"));
        audit.ProjectId.ShouldBe(world.Project);
        JsonSerializer.Deserialize<Dictionary<string, string>>(audit.Metadata).ShouldNotBeNull()
            .ShouldBe(new Dictionary<string, string> { ["provider"] = Provider });
    }

    /// <summary>
    /// With an active consent covering the project the provider receives only the masked payload, the call row carries
    /// the consent and payload digest, and exactly one evidence row names the call, digest and purpose that left.
    /// </summary>
    [Fact]
    public async Task Invoke_ActiveOptIn_SendsMaskedPayloadAndRecordsEvidence()
    {
        var provider = new SpyProvider();
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        var scope = JsonSerializer.Serialize(new { projects = new[] { world.Project } });
        var optinId = await SeedOptInAsync(world, HealingOptInStates.Active, scope);

        var invocation = await InvokeAsync(world, AuthoringRequest(world.Project));

        invocation.Result.Status.ShouldBe(HealingLlmStatuses.Ok);
        var sent = provider.Payloads.ShouldHaveSingleItem();
        sent.ShouldNotContain("jane.doe@example.com");
        sent.ShouldContain(MaskedMarker);
        var row = (await ReadCallsAsync(world)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Ok);
        row.OptinId.ShouldBe(optinId);
        row.RequestHash.ShouldBe(Sha256Of(sent));
        row.ReportHash.ShouldNotBeNull().ShouldStartWith("sha256:");
        var evidence = (await ReadEvidenceAsync(world)).ShouldHaveSingleItem();
        evidence.CallId.ShouldBe(row.Id);
        evidence.ProjectId.ShouldBe(world.Project);
        evidence.Provider.ShouldBe(Provider);
        evidence.OptinId.ShouldBe(optinId);
        evidence.ReportHash.ShouldBe(row.ReportHash);
        evidence.CategoryCount.ShouldBe(1);
        evidence.Category.ShouldBe(HealingLlmPurposes.AuthoringGeneration);
        (await ReadOptInAuditsAsync(world)).ShouldBeEmpty();
    }

    /// <summary>
    /// A revoke committed between two calls of the same gateway instance refuses the second call; the first call's
    /// proof and evidence stand and the second writes only its refused row and audit entry.
    /// </summary>
    [Fact]
    public async Task Invoke_RevokedBetweenTwoCalls_SecondCallIsRefused()
    {
        var provider = new SpyProvider();
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        var optinId = await SeedOptInAsync(world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope);

        await using var services = world.Provider.CreateAsyncScope();
        var gateway = services.ServiceProvider.GetRequiredService<HealingLlmGateway>();
        var first = await gateway.InvokeAsync(world.Org, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);
        first.IsSuccess.ShouldBeTrue(first.Error?.Message);
        await RevokeAsync(world, optinId);
        var second = await gateway.InvokeAsync(world.Org, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        second.IsSuccess.ShouldBeFalse();
        second.Error!.Details!.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.ProviderNotApproved);
        provider.Calls.ShouldBe(1);
        var rows = await ReadCallsAsync(world);
        rows.Count.ShouldBe(2);
        rows[0].Status.ShouldBe(HealingLlmStatuses.Ok);
        rows[0].OptinId.ShouldBe(optinId);
        rows[1].Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        rows[1].OptinId.ShouldBeNull();
        (await ReadEvidenceAsync(world)).ShouldHaveSingleItem().CallId.ShouldBe(rows[0].Id);
        var audit = (await ReadOptInAuditsAsync(world)).ShouldHaveSingleItem();
        audit.ObjectId.ShouldBe(rows[1].Id.ToString("D"));
    }

    /// <summary>
    /// A revoke committed after the hold is seen by the live read immediately before the send: the provider is not
    /// reached, the row is <c>blocked_no_optin</c> with its report, the hold and credit are returned and one audit
    /// entry is written.
    /// </summary>
    [Fact]
    public async Task Invoke_RevokedAfterTheHold_SendsNothingAndReturnsTheHold()
    {
        var provider = new SpyProvider();
        var scopes = new FaultingScopeFactory();
        await using var world = await StartAsync(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider));
            services.Replace(ServiceDescriptor.Singleton<ITenantScopeFactory>(sp =>
            {
                scopes.Inner = new NpgsqlTenantScopeFactory(sp.GetRequiredService<NpgsqlDataSource>());
                return scopes;
            }));
        });
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        var optinId = await SeedOptInAsync(world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope);
        // The third transaction is the one that reads consent again and then lets the send happen.
        scopes.Before(3, () => RevokeSync(world, optinId));

        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Details!.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.ProviderNotApproved);
        provider.Calls.ShouldBe(0);
        (await ReadBudgetUsedAsync(world)).ShouldBe((0m, 0));
        var credit = await ReadCreditSnapshotAsync(world);
        credit.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        credit.ReservedMicro.ShouldBe(0);
        credit.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        credit.Ledger.Select(entry => entry.Unit)
            .ShouldBe(["micro_credit_grant", "micro_credit_reserve", "micro_credit_refund"]);
        var row = (await ReadCallsAsync(world)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        row.Tokens.ShouldBe(0);
        row.Cost.ShouldBe(0m);
        row.ReportHash.ShouldNotBeNull().ShouldStartWith("sha256:");
        row.OptinId.ShouldBeNull();
        row.RequestHash.ShouldBeNull();
        (await ReadEvidenceAsync(world)).ShouldBeEmpty();
        (await ReadOptInAuditsAsync(world)).ShouldHaveSingleItem().ObjectId.ShouldBe(row.Id.ToString("D"));
    }

    /// <summary>
    /// A fault or a cancellation inside the live consent read before the send releases the budget hold and the credit
    /// reserve like a redaction fault: no provider call, no row, no evidence, nothing consumed.
    /// </summary>
    /// <param name="cancel">Whether the check is cancelled instead of faulting.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Invoke_ConsentCheckFaultOrCancellation_ReleasesTheHold(bool cancel)
    {
        var provider = new SpyProvider();
        var faulting = new FaultingScopeFactory();
        await using var world = await StartAsync(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider));
            services.Replace(ServiceDescriptor.Singleton<ITenantScopeFactory>(sp =>
            {
                faulting.Inner = new NpgsqlTenantScopeFactory(sp.GetRequiredService<NpgsqlDataSource>());
                return faulting;
            }));
        });
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        await SeedOptInAsync(world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope);

        using var cancelSource = new CancellationTokenSource();
        faulting.Arm(3, () => cancel
            ? new OperationCanceledException(CancelAndReturn(cancelSource))
            : new InvalidOperationException("consent read fault"));
        var token = cancel ? cancelSource.Token : TestContext.Current.CancellationToken;

        if (cancel)
        {
            await Should.ThrowAsync<OperationCanceledException>(
                () => InvokeRawAsync(world, AuthoringRequest(world.Project), token));
        }
        else
        {
            await Should.ThrowAsync<InvalidOperationException>(
                () => InvokeRawAsync(world, AuthoringRequest(world.Project), token));
        }

        provider.Calls.ShouldBe(0);
        (await ReadBudgetUsedAsync(world)).ShouldBe((0m, 0));
        var credit = await ReadCreditSnapshotAsync(world);
        credit.BalanceMicro.ShouldBe(HealingLlmCreditTestSupport.DefaultGrantMicro);
        credit.ReservedMicro.ShouldBe(0);
        credit.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        credit.Ledger.Select(entry => entry.Unit)
            .ShouldBe(["micro_credit_grant", "micro_credit_reserve", "micro_credit_refund"]);
        (await ReadCallsAsync(world)).ShouldBeEmpty();
        (await ReadEvidenceAsync(world)).ShouldBeEmpty();
    }

    /// <summary>
    /// A provider that throws after the send began keeps the attempt recorded with its proof and evidence, whether
    /// the settlement runs through the budget hold or through the credit-only mock path.
    /// </summary>
    /// <param name="provisionBudget">Whether a budget row backs the call.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Invoke_ProviderThrowsAfterSend_KeepsProofAndEvidence(bool provisionBudget)
    {
        var provider = new SpyProvider(_ => throw new InvalidOperationException("provider exploded"));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        if (provisionBudget)
        {
            await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        }

        var optinId = await SeedOptInAsync(world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope);

        await Should.ThrowAsync<InvalidOperationException>(
            () => InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken));

        var sent = provider.Payloads.ShouldHaveSingleItem();
        var row = (await ReadCallsAsync(world)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        row.OptinId.ShouldBe(optinId);
        row.RequestHash.ShouldBe(Sha256Of(sent));
        row.ReportHash.ShouldNotBeNull().ShouldStartWith("sha256:");
        var evidence = (await ReadEvidenceAsync(world)).ShouldHaveSingleItem();
        evidence.CallId.ShouldBe(row.Id);
        evidence.OptinId.ShouldBe(optinId);
        evidence.ReportHash.ShouldBe(row.ReportHash);
        evidence.Category.ShouldBe(HealingLlmPurposes.AuthoringGeneration);
    }

    /// <summary>A provider that refused before the send leaves no evidence row, even though the attempt is recorded.</summary>
    [Fact]
    public async Task Invoke_ProviderNotSent_RecordsNoEvidence()
    {
        var provider = new SpyProvider(_ => throw new HealingLlmNotSentException("refused before the send"));
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        await SeedOptInAsync(world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope);

        var invocation = await InvokeAsync(world, AuthoringRequest(world.Project));

        invocation.Result.Status.ShouldBe(HealingLlmStatuses.Error);
        var row = (await ReadCallsAsync(world)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.Error);
        row.Tokens.ShouldBe(0);
        row.Cost.ShouldBe(0m);
        row.OptinId.ShouldBeNull();
        row.RequestHash.ShouldBeNull();
        (await ReadEvidenceAsync(world)).ShouldBeEmpty();
    }

    /// <summary>
    /// Under the HTTP provider the configured destination is its host: an active consent for another host does not
    /// approve this one, so the call is refused before any reserve and no adapter is reached.
    /// </summary>
    [Fact]
    public async Task Invoke_HttpDestination_ConsentForAnotherHostIsRefused()
    {
        var provider = new SpyProvider();
        await using var world = await StartAsync(
            services => services.Replace(ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)),
            provider: HealingProviderSelection.Anthropic,
            environment: Environments.Production,
            baseAddress: $"https://{ConfiguredHttpHost}/",
            apiKeySecret: SecretNames.HealingLlmApiKey);
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        await SeedOptInAsync(
            world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope, OtherProvider);

        var result = await InvokeRawAsync(world, AuthoringRequest(world.Project), TestContext.Current.CancellationToken);

        result.IsSuccess.ShouldBeFalse();
        result.Error!.Details!.ShouldHaveSingleItem().Reason.ShouldBe(HealingLlmRefusals.ProviderNotApproved);
        provider.Calls.ShouldBe(0);
        var row = (await ReadCallsAsync(world)).ShouldHaveSingleItem();
        row.Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        (await ReadEvidenceAsync(world)).ShouldBeEmpty();
        var audit = (await ReadOptInAuditsAsync(world)).ShouldHaveSingleItem();
        JsonSerializer.Deserialize<Dictionary<string, string>>(audit.Metadata).ShouldNotBeNull()["provider"]
            .ShouldBe(ConfiguredHttpHost);
    }

    private static CancellationToken CancelAndReturn(CancellationTokenSource source)
    {
        source.Cancel();
        return source.Token;
    }

    private static string Sha256Of(string text) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static HealingLlmRequest AuthoringRequest(Guid project, string payload = Payload) =>
        new(project, HealingLlmPurposes.AuthoringGeneration, null, null, Model, PromptVersion, payload, null);
}
