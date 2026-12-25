using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

// The failure text and the failed locator of a finished attempt, read back from the shapes the two event writers
// store: the incident context and the failure facts a tracker draft is built from.
public sealed partial class ReconcileRunTests
{
    private const string ShapeError = "Error: expect(locator).toBeVisible() failed";
    private const string ShapeLocator =
        """{"strategy":"role","value":"button","name":"Save","action":"toBeVisible","match":"none"}""";

    [Fact]
    public async Task Failure_Of_An_Event_Sent_Through_The_Ingest_Route_Reaches_The_Incident_And_The_Failure_Facts()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartIncidentWorldAsync(owned.Name);
        // The world's plan leaves its last execution unanswered; the first already has a passed attempt.
        var execution = world.Plan.Executions[1];
        using var locator = JsonDocument.Parse(ShapeLocator);
        var sent = await IngestQaRequests.PostEventsAsync(
            world.Client,
            world.RunId,
            IngestQaRequests.Batch(IngestQaRequests.Event(
                Guid.CreateVersion7(), execution.ExecutionKey, sequence: 2, status: "failed",
                ext: new { schema = "playwright/1", error_summary = ShapeError, failed_locator = locator.RootElement })));
        sent.Status.ShouldBe(HttpStatusCode.OK, sent.ErrorMessage);
        IngestQaRequests.Acks(sent).Count.ShouldBe(1);

        // Sequence 1 is the step StartIncompleteRunAsync stores; declaring 3 keeps one event missing.
        await StartIncompleteRunAsync(world, declaredLastSequence: 3, declaredCount: 3);
        await DispatchOutboxAsync(world);
        await PollAsync(world, HealingDelivery);
        await PollAsync(world, RecordIncidents);
        var incidentId = await world.ScalarAsync<Guid>(
            $"select id from public.incident where org_id = '{world.Org:D}' and run_id = '{world.RunId:D}'");
        await DispatchOutboxAsync(world);
        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        while (await consumer.PollOnceAsync("default", Token) > 0)
        {
        }

        var row = JsonDocument.Parse(await world.ScalarAsync<string>(
            "select jsonb_build_object('error_text', error_text, 'strategy', locator_strategy, "
            + "'value', old_locator, 'name', old_locator_name, 'action', locator_action)::text "
            + $"from public.incident where id = '{incidentId:D}'")).RootElement;
        row.GetProperty("error_text").GetString().ShouldBe(ShapeError);
        row.GetProperty("strategy").GetString().ShouldBe("role");
        row.GetProperty("value").GetString().ShouldBe("button");
        row.GetProperty("name").GetString().ShouldBe("Save");
        row.GetProperty("action").GetString().ShouldBe("toBeVisible");

        var attemptId = await world.ScalarAsync<Guid>(
            $"select attempt_id from public.incident where id = '{incidentId:D}'");
        var (_, failure) = await ReadFailureFactsAsync(world, execution.ExecutionKey, attemptId, attemptNo: 1);
        failure.FailureMessage.ShouldBe(ShapeError);
    }

    [Fact]
    public async Task Failure_Of_A_Raw_Report_Event_Is_Still_Read()
    {
        await using var owned = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartIncidentWorldAsync(owned.Name);
        var attemptId = await SeedRuleFailureAsync(world, 0, 1, ShapeError, ShapeLocator, rawReportShape: true);

        var (attempt, failure) = await ReadFailureFactsAsync(
            world, world.Plan.Executions[0].ExecutionKey, attemptId, attemptNo: 2);

        attempt.ErrorSummary.ShouldBe(ShapeError);
        using var locator = JsonDocument.Parse(attempt.FailedLocatorJson.ShouldNotBeNull());
        locator.RootElement.GetProperty("name").GetString().ShouldBe("Save");
        failure.FailureMessage.ShouldBe(ShapeError);
    }

    private static async Task<(IncidentAttemptFacts Attempt, FailedAttemptFacts Failure)> ReadFailureFactsAsync(
        IngestTestWorld world, string executionKey, Guid attemptId, int attemptNo)
    {
        await using var services = world.Host.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var tenant = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, world.Project, false, Token);
        var attempt = await provider.GetRequiredService<IIncidentAttemptFacts>()
            .FindAsync(world.Project, world.RunId, attemptId, Token);
        var failure = await provider.GetRequiredService<IFailureFactsReader>()
            .FindAttemptAsync(world.Project, world.RunId, executionKey, attemptNo, Token);
        return (attempt.ShouldNotBeNull(), failure.ShouldNotBeNull());
    }
}
