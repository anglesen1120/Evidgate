using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// AC8: five slow hostile files for org A and one normal report for org B go through the real parse queue consumer
/// with the fair claim. The assertion is ordering-based: org B's task is terminal while at least two of org A's five
/// slow tasks are still unfinished, so A's backlog cannot starve B behind the worker's slots.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Docker")]
public sealed class ParseFairnessHostileTests(PostgresTenancyFixture fixture, SeaweedFsStore store, TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    private const int SlowFileCount = 5;

    private const int UnfinishedSlowFilesFloor = 2;

    private static readonly byte[] NormalReport =
        "<report><testcase name=\"checkout\" outcome=\"passed\"/></report>"u8.ToArray();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FairClaim_ServesOrgB_WhileOrgASlowFilesRemainUnfinished()
    {
        // The default wall clock: the bound is an order of claims, so no child here may depend on host speed.
        await using var world = await HostileParseWorld.StartAsync(fixture, store, hosts);

        var slowTaskIds = new List<Guid>();
        for (var index = 0; index < SlowFileCount; index++)
        {
            var body = HostileGeneratedShapes.BuildAttributes(
                HostileGeneratedShapes.SlowAttributeCount + index * 10_000);
            var artifactId = await world.SeedReadyArtifactAsync(world.Org, world.Project, body);
            slowTaskIds.Add(await world.EnqueueParseAsync(world.Org, artifactId, older: true));
        }

        var normalArtifactId = await world.SeedReadyArtifactAsync(world.OtherOrg, world.OtherProject, NormalReport);
        var normalTaskId = await world.EnqueueParseAsync(world.OtherOrg, normalArtifactId, older: false);

        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var run = consumer.RunAsync(ParseQueueSettings.QueueName, concurrency: 2, stop.Token);

        var bState = "queued";
        long unfinishedAtBTerminal = -1;
        // Far above any healthy run: a fairness regression must fail here instead of hanging the suite.
        var deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline && !Token.IsCancellationRequested)
        {
            bState = await world.ScalarAsync<string>(
                $"select state from public.task where id = '{normalTaskId:D}'");
            if (bState is "done" or "dead_letter")
            {
                var ids = string.Join(", ", slowTaskIds.Select(id => $"'{id:D}'::uuid"));
                unfinishedAtBTerminal = await world.ScalarAsync<long>(
                    $"select count(*) from public.task where id = any(array[{ids}]) "
                    + "and state not in ('done', 'dead_letter')");
                break;
            }

            await Task.Delay(10, Token);
        }

        await stop.CancelAsync();
        await run;

        bState.ShouldBe("done", "org B's normal report must finish on the real consumer");
        unfinishedAtBTerminal.ShouldBeGreaterThanOrEqualTo(
            UnfinishedSlowFilesFloor,
            "the fair claim must serve org B before org A's slow backlog drains");
        var artifactState = await world.ScalarAsync<string>(
            $"select state from public.artifact where id = '{normalArtifactId:D}'");
        artifactState.ShouldBe("ready", "a successful parse leaves the report's completion intact");
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"orgB terminal while {unfinishedAtBTerminal.ToString(CultureInfo.InvariantCulture)} of {SlowFileCount} orgA slow tasks were unfinished");
    }
}
