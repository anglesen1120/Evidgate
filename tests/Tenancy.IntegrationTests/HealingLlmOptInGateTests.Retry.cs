using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Modules.Healing;
using Evidgate.Modules.Healing.Application;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingLlmOptInGateTests
{
    private const string ChecklistSchema =
        """{"type":"object","required":["checklist"],"properties":{"checklist":{"type":"array","items":{"type":"string"}}},"additionalProperties":false}""";

    /// <summary>
    /// A revoke committed during the first attempt is seen by the live read that precedes the retry's send: the retry
    /// reaches no provider, records <c>blocked_no_optin</c> with the call's redaction report, adds no second evidence
    /// row and writes one refusal audit entry for the retry row.
    /// </summary>
    [Fact]
    public async Task Invoke_Revoked_Between_Retry_Attempts_Blocks_The_Retry_Without_A_Second_Send()
    {
        World? started = null;
        Guid optinId = default;
        var attempts = 0;
        var provider = new SpyProvider(_ =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
            {
                RevokeSync(started!, optinId);
                return new HealingLlmResult(HealingLlmStatuses.Ok, """{"checklist":"not-an-array"}""", 12, 0.01m);
            }

            return new HealingLlmResult(HealingLlmStatuses.Ok, Answer, 12, 0.01m);
        });

        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));
        started = world;
        await SeedBudgetAsync(world, capCost: 100m, capTokens: 100_000);
        optinId = await SeedOptInAsync(world, HealingOptInStates.Active, HealingLlmOptInTestSupport.AllProjectsScope);

        var request = new HealingLlmRequest(
            world.Project,
            HealingLlmPurposes.AuthoringGeneration,
            null,
            null,
            Model,
            PromptVersion,
            Payload,
            ChecklistSchema);
        var invocation = await InvokeAsync(world, request);

        invocation.Result.Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        invocation.Result.Content.ShouldBeNull();
        provider.Calls.ShouldBe(1);
        var sent = provider.Payloads.ShouldHaveSingleItem();
        sent.ShouldNotContain("jane.doe@example.com");
        sent.ShouldContain(MaskedMarker);

        var rows = await ReadCallsAsync(world);
        rows.Count.ShouldBe(2);
        var first = rows.Single(row => row.Attempt == 1);
        var retry = rows.Single(row => row.Attempt == 2);
        first.Status.ShouldBe(HealingLlmStatuses.SchemaViolation);
        first.OptinId.ShouldBe(optinId);
        first.RequestHash.ShouldBe(Sha256Of(sent));
        first.ReportHash.ShouldNotBeNull().ShouldStartWith("sha256:");
        first.Tokens.ShouldBe(12);
        first.Cost.ShouldBe(0.01m);

        retry.Status.ShouldBe(HealingLlmStatuses.BlockedNoOptin);
        retry.OptinId.ShouldBeNull();
        retry.RequestHash.ShouldBeNull();
        retry.ReportHash.ShouldBe(first.ReportHash);
        retry.Tokens.ShouldBe(0);
        retry.Cost.ShouldBe(0m);
        invocation.CallId.ShouldBe(retry.Id);

        var evidence = (await ReadEvidenceAsync(world)).ShouldHaveSingleItem();
        evidence.CallId.ShouldBe(first.Id);
        evidence.OptinId.ShouldBe(optinId);
        evidence.Provider.ShouldBe(Provider);
        evidence.ReportHash.ShouldBe(first.ReportHash);
        evidence.Category.ShouldBe(HealingLlmPurposes.AuthoringGeneration);

        var audit = (await ReadOptInAuditsAsync(world)).ShouldHaveSingleItem();
        audit.Action.ShouldBe("healing_llm.blocked_no_optin");
        audit.ActorType.ShouldBe(AuditActorTypes.System);
        audit.ActorId.ShouldBe("system");
        audit.ObjectType.ShouldBe("healing_llm_call");
        audit.ObjectId.ShouldBe(retry.Id.ToString("D"));
        audit.ProjectId.ShouldBe(world.Project);
        JsonSerializer.Deserialize<Dictionary<string, string>>(audit.Metadata).ShouldNotBeNull()
            .ShouldBe(new Dictionary<string, string> { ["provider"] = Provider });

        var credit = await ReadCreditSnapshotAsync(world);
        credit.ReservedMicro.ShouldBe(0, "the retry's budget hold and credit reserve are released when the retry sends nothing");
    }
}
