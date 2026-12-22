using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A scan that did not read every page of the same selection must never mark unseen items removed. Each test also
/// pins the other condition of its stop: removing the complete-scan guard marks the missing item, and removing the
/// checkpoint retention loses the resumable cursor.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncRunPartialScanTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncRunPartialScanTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static TrackerImportFilter Filter() => new("team-1", null, null, null, null, null, null);

    private async Task<TrackerSyncWorld> SeedTwoBugsAsync(SyncFakeSource source)
    {
        var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug), Issue("B2", TrackerItemKind.Bug));
        await world.SyncAsync();
        (await world.CountAsync("tracker_item")).ShouldBe(2);
        source.Pages.Clear();
        return world;
    }

    [Fact]
    public async Task CappedScan_NeverMarksUnseenItemsRemoved()
    {
        var source = new SyncFakeSource();
        await using var world = await SeedTwoBugsAsync(source);
        world.Holder.Value = world.Holder.Value with { MaxItems = 1 };
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = PageOf(null, Issue("B2", TrackerItemKind.Bug));

        var before = source.Calls.Count;
        await world.SyncAsync();

        source.Calls.Count.ShouldBe(before + 1);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("partial");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("item_cap");
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.ColumnTextAsync("scan_started_at")).ShouldBe("");
        (await world.ColumnTextAsync("scan_cursor")).ShouldBe("");
    }

    [Fact]
    public async Task ThrottledBeyondDeadline_NeverMarksUnseenItemsRemoved_AndKeepsTheCheckpoint()
    {
        var source = new SyncFakeSource();
        await using var world = await SeedTwoBugsAsync(source);
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = new ImportPageResult.Throttled(TimeSpan.FromMinutes(20));

        var beforeCalls = source.Calls.Count;
        var before = DateTimeOffset.UtcNow;
        await world.SyncAsync();
        var after = DateTimeOffset.UtcNow;

        source.Calls.Count.ShouldBe(beforeCalls + 2);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("partial");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("throttled");
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.ColumnTextAsync("scan_started_at")).ShouldNotBe("");
        (await world.ColumnTextAsync("scan_cursor")).ShouldBe("page-2");

        var next = await world.NextSyncAtAsync();
        next.ShouldBeGreaterThanOrEqualTo(before + TimeSpan.FromMinutes(20) - TimeSpan.FromSeconds(1));
        next.ShouldBeLessThanOrEqualTo(after + TimeSpan.FromMinutes(20) + TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task InterruptedScan_NeverMarksUnseenItemsRemoved_AndLeavesAResumableCheckpoint()
    {
        var source = new SyncFakeSource();
        await using var world = await SeedTwoBugsAsync(source);
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = PageOf(null, Issue("B2", TrackerItemKind.Bug));
        var failed = 0;
        source.Intercept = (call, _) =>
        {
            if (call.Cursor == "page-2" && Interlocked.Increment(ref failed) == 1)
            {
                throw new InvalidOperationException("provider transport dropped");
            }

            return Task.CompletedTask;
        };
        var runId = await world.QueueAsync();
        var interrupted = await Should.ThrowAsync<InvalidOperationException>(() => world.DeliverAsync(runId, TestContext.Current.CancellationToken));

        interrupted.Message.ShouldBe("provider transport dropped");
        (await world.ColumnTextAsync("run_state")).ShouldBe("queued");
        (await world.ColumnTextAsync("run_id")).ShouldBe(runId.ToString("D"));
        (await world.ColumnTextAsync("scan_cursor")).ShouldBe("page-2");
        (await world.ColumnTextAsync("scan_started_at")).ShouldNotBe("");
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.CountsAsync("scan_counts")).GetProperty("read").GetInt32().ShouldBe(1);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("");

        // The redelivery takes the released run at once, with no lease edit.
        var callsBeforeRetry = source.Calls.Count;
        await world.DeliverAsync(runId, TestContext.Current.CancellationToken);

        source.Calls.Skip(callsBeforeRetry).Select(call => call.Cursor).ShouldBe(["page-2"]);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("");
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(1);
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
    }

    [Fact]
    public async Task SkippedIssueScan_NeverMarksUnseenItemsRemoved()
    {
        var source = new SyncFakeSource();
        await using var world = await SeedTwoBugsAsync(source);
        source.Pages[Start] = new ImportPageResult.Page([Issue("B1", TrackerItemKind.Bug)], null, Skipped: 1);

        await world.SyncAsync();

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("skipped_items");
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.ColumnTextAsync("scan_started_at")).ShouldBe("");
        (await world.CountsAsync("last_counts")).GetProperty("skipped").GetInt32().ShouldBe(1);
    }
}
