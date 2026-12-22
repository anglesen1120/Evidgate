using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class HealingLlmGatewayTests
{
    /// <summary>
    /// A cancel between a refused answer and its retry sends nothing more, refunds the reserve and still leaves a row
    /// under the credit call id, where a caller looks for what was sent.
    /// </summary>
    [Fact]
    public async Task InvokeHealingLlm_CancelBeforeTheRetry_LeavesTheCallIdRowAndRefunds()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var provider = new DelegateProvider(async _ =>
        {
            await cancel.CancelAsync();
            return new HealingLlmResult(HealingLlmStatuses.Ok, """{"checklist":"not-an-array"}""", 12, 0.01m);
        });
        await using var world = await StartAsync(services => services.Replace(
            ServiceDescriptor.Singleton<IHealingLlmProvider>(provider)));

        await Should.ThrowAsync<OperationCanceledException>(
            () => InvokeRawAsync(world, AuthoringRequest(world.Project, ChecklistSchema), cancel.Token));

        var snapshot = await ReadCreditSnapshotAsync(world);
        var refund = snapshot.Entries.Single(entry => entry.Kind == "refund");
        refund.AmountMicro.ShouldBe(CreditReserveMicro);
        snapshot.Entries.ShouldNotContain(entry => entry.Kind == "consume");
        snapshot.ReservedMicro.ShouldBe(0);
        AssertAccountIsFold(snapshot);
        var rows = await ReadCallsAsync(world);
        rows.Count.ShouldBe(2);
        rows.Single(row => row.Id == refund.CallId).Status.ShouldBe(HealingLlmStatuses.Error);
    }
}
