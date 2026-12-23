// The wake-up a bound manual run close delivers: it really aggregates the release, and because manual evidence is not an
// input yet, a second delivery over the same inputs leaves every decision row as it was.
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Policy.Application.Releases;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseAggregationTests
{
    [Fact]
    public async Task ManualClosedWakeUp_WithEqualInputs_KeepsDecisionRowsByteIdentical()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-wake", "active", ("web", 'a'));
        var policy = await PolicyAsync(world, 'c');
        await BoundRunAsync(world, release, "web", 'a', policy, "PASS");

        world.Api.Services.GetServices<OutboxSubscription>().ShouldContain(new OutboxSubscription(
            ManualRunClosedContract.OutboxTaskType,
            ReleaseAggregateContract.ManualClosedTaskType));

        // The first delivery writes the decision, so the second one is known to run the aggregation and add nothing.
        await DeliverManualClosedAsync(world, release);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        var before = await DecisionRowsAsync(world, release);

        await DeliverManualClosedAsync(world, release);

        var after = await DecisionRowsAsync(world, release);
        after.ShouldBe(before);
        (await DecisionCountAsync(world, release)).ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage($"decision rows before and after the second manual-close wake-up: {after}");
    }

    private static async Task DeliverManualClosedAsync(RunCreationTests.World world, Guid release)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await OpenScope(world, cancellationToken);
        var handler = new ReleaseAggregateOnManualClosedTaskHandler(world.Api.Services.GetRequiredService<IServiceScopeFactory>());

        await handler.HandleAsync(
            new ManualRunClosedPayload(release, Guid.CreateVersion7(), Guid.CreateVersion7()),
            scope,
            cancellationToken);
        await scope.CommitAsync(cancellationToken);
    }

    private Task<string> DecisionRowsAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select coalesce(json_agg(d order by d.id)::text, '[]') from public.release_decision d
             where d.org_id = '{world.Org}' and d.release_id = '{release}'
            """);
}
