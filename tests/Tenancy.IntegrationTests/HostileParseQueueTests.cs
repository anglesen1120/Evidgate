using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A child that dies of its memory limit, driven through the real parse queue, handler and out-of-process child: the
/// artifact ends rejected, never left <c>ready</c>.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Docker")]
public sealed class HostileParseQueueTests(PostgresTenancyFixture fixture, SeaweedFsStore store, TenancyHostPool hosts)
    : IClassFixture<SeaweedFsStore>, IClassFixture<TenancyHostPool>
{
    /// <summary>Above the largest attribute count the child's heap limit still admits.</summary>
    private const int BombAttributeCount = 2_000_000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MemoryBomb_ThroughTheParseQueue_RejectsTheArtifactAsParseOom()
    {
        await using var world = await HostileParseWorld.StartAsync(fixture, store, hosts);
        var artifactId = await world.SeedReadyArtifactAsync(
            world.Org, world.Project, HostileGeneratedShapes.BuildAttributes(BombAttributeCount));
        var taskId = await world.EnqueueParseAsync(world.Org, artifactId, older: false);

        var consumer = world.Host.Services.GetRequiredService<TaskConsumer>();
        (await consumer.PollOnceAsync(ParseQueueSettings.QueueName, Token)).ShouldBe(1);

        (await world.ScalarAsync<string>($"select state from public.artifact where id = '{artifactId:D}'"))
            .ShouldBe("rejected");
        (await world.ScalarAsync<string>($"select failure_code from public.artifact where id = '{artifactId:D}'"))
            .ShouldBe("parse_oom");
        (await world.ScalarAsync<string>($"select state from public.task where id = '{taskId:D}'")).ShouldBe("done");
    }
}
