using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Trackers.Application;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>The page loop on its own: the item cap, the deadline flush rule and the progress kept after a refused page.</summary>
public sealed class TrackerImportRunnerTests
{
    [Fact]
    public async Task Run_ReadBefore_CountsTowardTheItemCap()
    {
        var clock = Clock();
        var source = new FakeImportSource();
        source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Bug), Issue("S2", TrackerItemKind.Bug));
        var writes = new List<int>();
        var request = new TrackerRunRequest(source, "token", new TrackerImportFilter("team-1", null, null, null, null, null, null), null, [], ReadBefore: 1, StopFlushingAtDeadline: true);

        var end = await new TrackerImportRunner(clock).RunAsync(
            request,
            (write, _) =>
            {
                writes.Add(write.Issues.Count);
                return ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally { ItemsOnly = write.Issues.Count }, [])));
            },
            new TrackerImportLimits { MaxItems = 2 },
            TestContext.Current.CancellationToken);

        end.StopReason.ShouldBe("item_cap");
        end.Tally.Read.ShouldBe(2);
        end.CommittedUnits.ShouldBe(1);
        writes.ShouldBe([1]);
    }

    [Fact]
    public async Task Run_AtTheDeadline_FitsWaitingChildrenIntoTheCursorInsteadOfFlushing()
    {
        var clock = Clock();
        var source = new FakeImportSource();
        source.Pages[Start] = PageOf(null, Issue("S0", TrackerItemKind.Story, "E1"), Issue("S1", TrackerItemKind.Story, "E1"));
        var calls = 0;
        var pending = new[] { new PendingParent("S0", "E1"), new PendingParent("S1", "E1") };
        var request = new TrackerRunRequest(source, "token", Filter(), null, [], ReadBefore: 0, StopFlushingAtDeadline: true);

        var end = await new TrackerImportRunner(clock).RunAsync(
            request,
            (write, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                    return ValueTask.FromResult(Result.Success(
                        new PageOutcome(new ImportTally { Created = write.Issues.Count }, pending, Deferred: 1)));
                }

                return ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally(), [])));
            },
            new TrackerImportLimits { MaxLinksPerUnit = 1, Deadline = TimeSpan.FromSeconds(30) },
            TestContext.Current.CancellationToken);

        calls.ShouldBe(1);
        end.StopReason.ShouldBe("deadline");
        end.CommittedUnits.ShouldBe(1);
        end.Tally.Created.ShouldBe(2);
        end.Pending.ShouldBe(pending);
        TrackerImportCursor.TryWrite(end.Cursor, end.Pending, out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Run_AtTheDeadline_FinishesAFlushTheCursorCannotCarry()
    {
        var clock = Clock();
        var source = new FakeImportSource();
        var issues = Enumerable.Range(0, 400).Select(index => Issue($"S{index}", TrackerItemKind.Story, "E1")).ToArray();
        source.Pages[Start] = PageOf(null, issues);
        var pending = issues.Select(issue => new PendingParent(issue.ProviderId, "E1")).ToArray();
        var calls = 0;
        var request = new TrackerRunRequest(source, "token", Filter(), null, [], ReadBefore: 0, StopFlushingAtDeadline: true);

        var end = await new TrackerImportRunner(clock).RunAsync(
            request,
            (write, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                    return ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally { Created = write.Issues.Count }, pending, Deferred: 1)));
                }

                return ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally(), [])));
            },
            new TrackerImportLimits { MaxLinksPerUnit = 1, Deadline = TimeSpan.FromSeconds(30) },
            TestContext.Current.CancellationToken);

        calls.ShouldBe(2);
        end.StopReason.ShouldBeNull();
        end.CommittedUnits.ShouldBe(2);
        end.Pending.ShouldBeEmpty();
    }

    [Fact]
    public async Task Run_AlwaysFinishesFlushUnitsWhenConfiguredNotToStop()
    {
        var clock = Clock();
        var source = new FakeImportSource();
        source.Pages[Start] = PageOf(null, Issue("S0", TrackerItemKind.Story, "E1"), Issue("S1", TrackerItemKind.Story, "E1"));
        var pending = new[] { new PendingParent("S0", "E1"), new PendingParent("S1", "E1") };
        var calls = 0;
        var request = new TrackerRunRequest(source, "token", Filter(), null, [], ReadBefore: 0, StopFlushingAtDeadline: false);

        var end = await new TrackerImportRunner(clock).RunAsync(
            request,
            (write, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    clock.Advance(TimeSpan.FromMinutes(1));
                    return ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally { Created = write.Issues.Count }, pending, Deferred: 1)));
                }

                return ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally(), [])));
            },
            new TrackerImportLimits { MaxLinksPerUnit = 1, Deadline = TimeSpan.FromSeconds(30) },
            TestContext.Current.CancellationToken);

        calls.ShouldBe(2);
        end.StopReason.ShouldBeNull();
        end.CommittedUnits.ShouldBe(2);
        end.Pending.ShouldBeEmpty();
        end.Tally.Created.ShouldBe(2);
    }

    [Fact]
    public async Task Run_PreconditionFailedOnASecondPage_ReportsCommittedProgressAndCursor()
    {
        var clock = Clock();
        var source = new FakeImportSource();
        source.Pages[Start] = PageOf("c2", Issue("S1", TrackerItemKind.Story));
        source.Pages["c2"] = PageOf(null, Issue("S2", TrackerItemKind.Story));
        var calls = 0;
        var request = new TrackerRunRequest(source, "token", Filter(), null, [], ReadBefore: 0, StopFlushingAtDeadline: true);

        var end = await new TrackerImportRunner(clock).RunAsync(
            request,
            (write, _) =>
            {
                calls++;
                return calls == 1
                    ? ValueTask.FromResult(Result.Success(new PageOutcome(new ImportTally { Created = write.Issues.Count }, [])))
                    : ValueTask.FromResult(Result.Failure<PageOutcome>(Error.PreconditionFailed("stale page")));
            },
            new TrackerImportLimits(),
            TestContext.Current.CancellationToken);

        end.ApplyError!.Status.ShouldBe(412);
        end.CommittedUnits.ShouldBe(1);
        end.Tally.Created.ShouldBe(1);
        end.Cursor.ShouldBe("c2");

        var response = TrackerImportService.SummariseRun(end);

        response.IsSuccess.ShouldBeTrue();
        response.Value.Partial.ShouldBeTrue();
        response.Value.StopReason.ShouldBe("unavailable");
        response.Value.NextCursor.ShouldBe("c2");
        response.Value.IssuesRead.ShouldBe(1);
        response.Value.RequirementsCreated.ShouldBe(1);
    }

    [Fact]
    public void SummariseRun_OnlyA412AfterProgressKeepsTheCounts()
    {
        var tally = new ImportTally { Read = 3, Created = 1, Updated = 1, Unchanged = 1 };
        var precondition = new TrackerRunEnd(tally, [], "c2", "failed", null, Error.PreconditionFailed("stale page"), CommittedUnits: 1);
        var refused = new TrackerRunEnd(tally, [], "c2", "failed", null, Error.Invalid("bad page"), CommittedUnits: 1);
        var beforeAny = new TrackerRunEnd(tally, [], "c2", "failed", null, Error.PreconditionFailed("stale page"), CommittedUnits: 0);

        var kept = TrackerImportService.SummariseRun(precondition).Value;
        TrackerImportService.SummariseRun(refused).IsSuccess.ShouldBeFalse();
        TrackerImportService.SummariseRun(beforeAny).IsSuccess.ShouldBeFalse();
        kept.Partial.ShouldBeTrue();
        kept.StopReason.ShouldBe("unavailable");
        kept.NextCursor.ShouldBe("c2");
        kept.IssuesRead.ShouldBe(3);
        kept.RequirementsCreated.ShouldBe(1);
        kept.RequirementsUpdated.ShouldBe(1);
        kept.IssuesUnchanged.ShouldBe(1);
    }

    private static FakeTimeProvider Clock() => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static TrackerImportFilter Filter() => new("team-1", null, null, null, null, null, null);
}
