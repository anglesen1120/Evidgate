// The wake-up a bound manual run close delivers: the event the close route stores really aggregates the release through
// the subscribed handler, and because manual evidence is not an input yet, it leaves an existing decision as it was.
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseAggregationTests
{
    [Fact]
    public async Task ManualClosedWakeUp_WithEqualInputs_KeepsDecisionRowsByteIdentical()
    {
        // The Api host carries no task registry; composing the queue without a hosted service lets the test deliver.
        await using var world = await RunCreationTests.StartAsync(
            _fixture,
            services: services => services.AddEvidgateTasks(new ConfigurationBuilder().Build()),
            hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-wake", "active", ("web", 'a'));
        var policy = await PolicyAsync(world, 'c');
        await BoundRunAsync(world, release, "web", 'a', policy, "PASS");

        // The first close's wake-up writes the decision, so the second one meets an existing decision.
        await DeliverManualClosedAsync(world, await CloseBoundManualRunAsync(world, release, "WAKE-001", position: 0));
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        var before = await DecisionRowsAsync(world, release);

        await DeliverManualClosedAsync(world, await CloseBoundManualRunAsync(world, release, "WAKE-002", position: 1));

        var after = await DecisionRowsAsync(world, release);
        after.ShouldBe(before);
        (await DecisionCountAsync(world, release)).ShouldBe(1);
        TestContext.Current.SendDiagnosticMessage($"decision rows before and after the second manual-close wake-up: {after}");
    }

    /// <summary>Seeds a one-case run bound to the release, closes it through the route and returns the stored event.</summary>
    private async Task<string> CloseBoundManualRunAsync(RunCreationTests.World world, Guid release, string code, int position)
    {
        var (node, item, testCase, version, run) =
            (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        var tenant = $"'{world.Org:D}', '{world.Project:D}'";
        await _fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values ('{node:D}', {tenant}, null, 'module', '{code}', {position});
            insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values ('{item:D}', {tenant}, '{node:D}', 'Wake item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{testCase:D}', {tenant}, '{item:D}', '{code}', 'Wake case', {ManualRunJson.NoSteps}::jsonb, 'high', 'approved', 'manual');
            insert into public.authoring_version (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source)
            values ('{version:D}', {tenant}, 'manual_test_case', '{testCase:D}', 1, gen_random_uuid(), 'create', '{"{}"}'::jsonb, 'sha256:' || repeat('a', 64), 'manual');
            insert into public.manual_run (id, org_id, project_id, name, build_label, release_id)
            values ('{run:D}', {tenant}, '{code}', 'b1', '{release:D}');
            insert into public.manual_run_case (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            values (gen_random_uuid(), {tenant}, '{run:D}', '{testCase:D}', '{version:D}', 1);
            """);

        var closed = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/manual-runs/{run:D}/close",
            world.Admin,
            idempotencyKey: NewKey());
        closed.Status.ShouldBe(HttpStatusCode.OK, closed.ErrorMessage);

        return await _fixture.ScalarAsync<string>(
            world.Database,
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and task_type = '{ManualRunClosedContract.OutboxTaskType}' and aggregate_id = '{run:D}'");
    }

    // The stored payload goes through the subscription and the registry, so a drift between the two modules' shapes fails here.
    private static async Task DeliverManualClosedAsync(RunCreationTests.World world, string payload)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var subscription = world.Api.Services.GetServices<OutboxSubscription>()
            .Single(s => s.SourceTaskType == ManualRunClosedContract.OutboxTaskType);
        world.Api.Services.GetRequiredService<ITaskHandlerRegistry>()
            .TryGet(subscription.DeliveryTaskType, out var handler).ShouldBeTrue();
        await using var scope = await OpenScope(world, cancellationToken);
        await handler!.InvokeAsync(payload, scope, cancellationToken);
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
