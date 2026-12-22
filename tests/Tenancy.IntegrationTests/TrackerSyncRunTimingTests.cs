using System.Diagnostics;
using System.Globalization;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Measures a repeat sync of 5,000 unchanged items through a fake source against the 240 s run deadline and prints
/// the elapsed time and the per-page unit timings, so the team can decide whether batched page writes are needed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncRunTimingTests
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly ITestOutputHelper _output;

    public TrackerSyncRunTimingTests(PostgresTenancyFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [Fact]
    public async Task FiveThousandUnchangedItems_FinishInsideTheRunDeadline()
    {
        const int total = 5_000;
        const int pageSize = 100;
        var source = new SyncFakeSource();
        for (var page = 0; page < total / pageSize; page++)
        {
            var issues = Enumerable.Range(page * pageSize, pageSize)
                .Select(index => Issue($"B{index:D5}", TrackerItemKind.Bug))
                .ToArray();
            var next = (page + 1) * pageSize < total ? $"page-{page + 1}" : null;
            source.Pages[page == 0 ? Start : $"page-{page}"] = PageOf(next, issues);
        }

        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(new TrackerImportFilter("team-1", null, null, null, null, null, null));
        await world.SyncAsync();
        (await world.CountAsync("tracker_item")).ShouldBe(total);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        var auditBefore = (await world.AuditTextAsync()).Count;

        source.BeginTiming();
        var watch = Stopwatch.StartNew();
        await world.SyncAsync();
        watch.Stop();

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.CountAsync("tracker_item")).ShouldBe(total);
        (await world.CountAsync("requirement_version")).ShouldBe(0);
        var auditAfter = (await world.AuditTextAsync()).Count;

        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(240));

        var calls = source.CallTimes;
        calls.Count.ShouldBe(total / pageSize);
        var intervals = new List<double>(calls.Count);
        for (var index = 0; index < calls.Count; index++)
        {
            var end = index + 1 < calls.Count ? calls[index + 1] : watch.Elapsed;
            intervals.Add((end - calls[index]).TotalMilliseconds);
        }

        _output.WriteLine(
            $"5000 unchanged items: elapsed={watch.Elapsed.TotalMilliseconds:F0} ms of 240000 ms deadline; " +
            $"pages={calls.Count}; first_fetch_at={calls[0].TotalMilliseconds:F0} ms; " +
            $"page_unit_ms min={intervals.Min().ToString("F1", CultureInfo.InvariantCulture)} " +
            $"avg={intervals.Average().ToString("F1", CultureInfo.InvariantCulture)} " +
            $"max={intervals.Max().ToString("F1", CultureInfo.InvariantCulture)}; " +
            $"audit_rows_added={auditAfter - auditBefore}; " +
            $"all_ms=[{string.Join(", ", intervals.Select(value => value.ToString("F1", CultureInfo.InvariantCulture)))}]");
    }
}
