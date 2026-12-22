using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The authoring call cost read over real PostgreSQL: sent attempts sum and count, blocked rows stay apart, the
/// window is half-open, and the run ids split into blocked and unsettled.
/// </summary>
[Trait("Category", "Docker")]
public sealed class AuthoringCallCostReaderTests
{
    private readonly PostgresTenancyFixture _fixture;

    public AuthoringCallCostReaderTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task AuthoringCallCost_Window_SplitsSentBlockedAndUnreconciledRuns()
    {
        await using var world = await AiCreditTestWorld.StartAsync(_fixture);
        var from = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var to = from.AddDays(2);
        var sentRun = Guid.CreateVersion7();
        var blockedRun = Guid.CreateVersion7();
        var earlierRun = Guid.CreateVersion7();

        await world.Fixture.ExecuteAsync(world.Database, $"""
            insert into public.healing_llm_call
                (id, org_id, project_id, purpose, model, prompt_version, status, cost_micro, created_at,
                 redaction_report_hash)
            values
                ('{sentRun:D}', '{world.Org:D}', '{world.Project:D}', 'authoring_generation', 'test-model', 'v1',
                 'ok', 250, '2026-01-01T12:00:00Z', null),
                ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 'authoring_generation', 'test-model', 'v1',
                 'timeout', null, '2026-01-02T01:00:00Z', null),
                ('{blockedRun:D}', '{world.Org:D}', '{world.Project:D}', 'authoring_generation', 'test-model', 'v1',
                 'blocked_leak', null, '2026-01-02T02:00:00Z', 'sha256:{new string('c', 64)}'),
                ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', 'authoring_generation', 'test-model', 'v1',
                 'ok', 999, '2026-01-03T00:00:00Z', null),
                ('{earlierRun:D}', '{world.Org:D}', '{world.Project:D}', 'authoring_generation', 'test-model', 'v1',
                 'ok', 400, '2025-12-31T23:59:59Z', null);
            """);

        await using var services = world.Api.Services.CreateAsyncScope();
        var provider = services.ServiceProvider;
        await using var scope = await provider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, world.Project, true, TestContext.Current.CancellationToken);
        var cost = await provider.GetRequiredService<IAuthoringCallCostReader>().ReadAsync(
            world.Org, from, to, [sentRun, blockedRun, earlierRun], TestContext.Current.CancellationToken);

        cost.CostMicro.ShouldBe(250, "the end instant and the blocked row carry no metered cost");
        cost.Calls.ShouldBe(2, "the timeout attempt was sent; the blocked row was not");
        cost.UnmeteredCalls.ShouldBe(1);
        cost.BlockedCalls.ShouldBe(1);
        cost.CountedRuns.ShouldBe(1, "a run whose call was sent before the window belongs to the window before it");
        cost.BlockedRuns.ShouldBe(1);
        cost.UnreconciledRuns.ShouldBe(1, "the sent run has no settlement entry yet");
    }
}
