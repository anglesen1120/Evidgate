// Aggregation null-safety for label-only release components: a component without a digest must never be chosen,
// even when a direct binding row says the run recorded nothing (the case where null equality would have matched).
#pragma warning disable CA1861
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseAggregationTests
{
    /// <summary>An active release with one digest component (web 'a') and one label-only component (api).</summary>
    private async Task<Guid> ReleaseWithLabelOnlyAsync(RunCreationTests.World world, string name)
    {
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, name, state: null, ("web", 'a'));
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.release_component (id, org_id, release_id, component_key, label)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{release:D}', 'api', 'label-build');
            update public.release set state = 'active' where org_id = '{world.Org:D}' and id = '{release:D}';
            """);
        return release;
    }

    [Fact]
    public async Task LabelOnlyComponent_WithOnlyANoDigestBinding_StillNotPass()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseWithLabelOnlyAsync(world, "label-bind-null");
        var policy = await PolicyAsync(world, 'c');
        await BoundRunAsync(world, release, "web", 'a', policy, "PASS");

        // The direct binding's run recorded no digest at all for 'api', so binding.RunDigest is null too: the old
        // string.Equals(null, null) match would have picked this run's PASS verdict.
        var run = await RunAsync(world, ("other", 'z'));
        await InsertBindingAsync(world, release, run, "api");
        await InsertEvaluationAsync(world, run, policy, "PASS");

        await AggregateAsync(world, release);

        var decision = await ScalarAsync<string>(world, release, "decision");
        TestContext.Current.SendDiagnosticMessage($"label-only release with null-digest binding decision: {decision}");
        decision.ShouldNotBe("PASS");
        decision.ShouldBe("INCONCLUSIVE");
        (await ScalarAsync<string>(world, release, "completeness")).ShouldBe("incomplete");
        (await ReasonsAsync(world, release)).ShouldBe(["component_run_unbound"]);
    }

    [Fact]
    public async Task LabelOnlyComponent_WithExceptionalBinding_IsAGapNotAPass()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseWithLabelOnlyAsync(world, "label-mixed");
        var policy = await PolicyAsync(world, 'c');
        await BoundRunAsync(world, release, "web", 'a', policy, "PASS");

        // A run carrying a digest for 'api' and bound directly (the route refuses this) still matches no digest.
        var run = await RunAsync(world, ("api", 'b'));
        await InsertBindingAsync(world, release, run, "api");
        await InsertEvaluationAsync(world, run, policy, "PASS");

        await AggregateAsync(world, release);

        var decision = await ScalarAsync<string>(world, release, "decision");
        TestContext.Current.SendDiagnosticMessage($"matching PASS plus label-only component decision: {decision}");
        decision.ShouldNotBe("PASS");
        decision.ShouldBe("INCONCLUSIVE");
        (await ReasonsAsync(world, release)).ShouldBe(["component_run_unbound"]);
    }

    [Fact]
    public async Task LabelOnlyComponent_FailFromAnotherComponentStillWins()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseWithLabelOnlyAsync(world, "label-fail");
        var policy = await PolicyAsync(world, 'c');
        await BoundRunAsync(world, release, "web", 'a', policy, "FAIL");

        await AggregateAsync(world, release);

        var decision = await ScalarAsync<string>(world, release, "decision");
        TestContext.Current.SendDiagnosticMessage($"label-only release with failing component decision: {decision}");
        decision.ShouldBe("FAIL");
        (await ReasonsAsync(world, release)).ShouldBe(["component_failed", "component_run_unbound"]);
    }
}
