using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Trackers.Application;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The sync run over the real host, writer, page unit and runner: the version rule of a repeat run, removal marking
/// only after a complete scan of the same selection, one run per connection, token refresh and mid-run disconnect.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncRunTests
{
    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncRunTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static TrackerImportFilter Filter(string resource = "team-1") =>
        new(resource, null, null, null, null, null, null);

    [Fact]
    public async Task RepeatSync_UnchangedAndRenameAndParentChangeAppendNoVersion_OneEditedBodyAppendsExactlyOne()
    {
        var source = new SyncFakeSource();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("E2", TrackerItemKind.Epic),
            Issue("S1", TrackerItemKind.Story, "E1", "Pays by card."));

        await world.SyncAsync();
        (await world.VersionsOfAsync("S1")).ShouldBe(1);

        // Same body again: an unchanged item appends no version.
        await world.SyncAsync();
        (await world.VersionsOfAsync("S1")).ShouldBe(1);

        // One edited body appends exactly one version.
        source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("E2", TrackerItemKind.Epic),
            Issue("S1", TrackerItemKind.Story, "E1", "Pays by cash."));
        await world.SyncAsync();
        (await world.VersionsOfAsync("S1")).ShouldBe(2);

        // A provider key rename updates the item without a new requirement version.
        source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("E2", TrackerItemKind.Epic),
            new ImportedIssue(
                "S1", "RENAMED-1", TrackerItemKind.Story, "Title of S1", "Pays by cash.",
                "https://tracker.example.test/S1", "E1", []));
        await world.SyncAsync();
        (await world.VersionsOfAsync("S1")).ShouldBe(2);

        // A parent change updates the link without a new requirement version.
        source.Pages[Start] = PageOf(
            null,
            Issue("E1", TrackerItemKind.Epic),
            Issue("E2", TrackerItemKind.Epic),
            new ImportedIssue(
                "S1", "RENAMED-1", TrackerItemKind.Story, "Title of S1", "Pays by cash.",
                "https://tracker.example.test/S1", "E2", []));
        await world.SyncAsync();
        (await world.VersionsOfAsync("S1")).ShouldBe(2);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("");
    }

    [Fact]
    public async Task CompleteScan_MarksExactlyTheMissingItems_AndAReturningItemIsUnmarked()
    {
        var source = new SyncFakeSource();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf(
            null, Issue("B1", TrackerItemKind.Bug), Issue("B2", TrackerItemKind.Bug), Issue("B3", TrackerItemKind.Bug));

        await world.SyncAsync();
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.IsRemovedAsync("B3")).ShouldBeFalse();

        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));
        await world.SyncAsync();

        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeTrue();
        (await world.IsRemovedAsync("B3")).ShouldBeTrue();
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.CountsAsync("last_counts")).GetProperty("removed").GetInt32().ShouldBe(2);

        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug), Issue("B2", TrackerItemKind.Bug));
        await world.SyncAsync();

        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.IsRemovedAsync("B3")).ShouldBeTrue();
        (await world.CountsAsync("last_counts")).GetProperty("removed").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task CompleteScan_QueryWithOwnOrderBy_NeverMarksItemsRemoved_AndOneWithoutMarksAgain()
    {
        var ordered = new TrackerImportFilter(
            "cloud-1", "project = EVG ORDER BY updated DESC", null, null, null, null, null);
        var source = new SyncFakeSource(TrackerProvider.JiraCloud);
        await using (var world = await TrackerSyncWorld.StartAsync(_fixture, source, provider: TrackerProvider.JiraCloud))
        {
            await world.SelectAsync(ordered);
            source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug), Issue("B2", TrackerItemKind.Bug));
            await world.SyncAsync();
            source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));
            await world.SyncAsync();

            (await world.IsRemovedAsync("B1")).ShouldBeFalse();
            (await world.IsRemovedAsync("B2")).ShouldBeFalse();
            (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
            (await world.ColumnTextAsync("last_reason")).ShouldBe("");
            (await world.CountsAsync("last_counts")).GetProperty("removed").GetInt32().ShouldBe(0);
        }

        var plain = new SyncFakeSource(TrackerProvider.JiraCloud);
        await using var control = await TrackerSyncWorld.StartAsync(_fixture, plain, provider: TrackerProvider.JiraCloud);
        await control.SelectAsync(ordered with { Query = "project = EVG" });
        plain.Pages[Start] = PageOf(null, Issue("C1", TrackerItemKind.Bug), Issue("C2", TrackerItemKind.Bug));
        await control.SyncAsync();
        plain.Pages[Start] = PageOf(null, Issue("C1", TrackerItemKind.Bug));
        await control.SyncAsync();

        (await control.IsRemovedAsync("C2")).ShouldBeTrue();
        (await control.CountsAsync("last_counts")).GetProperty("removed").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task CompleteScan_UnderAnotherSelection_NeverMarksItemsOfTheFirstSelection()
    {
        var source = new SyncFakeSource();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter("team-1"));
        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug), Issue("B2", TrackerItemKind.Bug));
        await world.SyncAsync();

        await world.SelectAsync(Filter("team-2"));
        source.Pages[Start] = PageOf(null, Issue("B3", TrackerItemKind.Bug));
        await world.SyncAsync();

        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.IsRemovedAsync("B3")).ShouldBeFalse();
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
    }

    [Fact]
    public async Task SecondDeliveryOfTheRunningRun_IsDeferredUntilTheLeaseEnds_AndWritesNothing()
    {
        // Removing the claim condition lets the second delivery fetch and scan too, so source.Calls grows past one;
        // answering success instead of deferring would drop the run if the first attempt crashed.
        var source = new SyncFakeSource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Intercept = async (call, cancellationToken) =>
        {
            if (call.Cursor is null)
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(cancellationToken);
            }
        };

        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf(null, Issue("S1", TrackerItemKind.Story, null, "Pays by card."));
        var runId = await world.QueueAsync();

        var first = world.DeliverAsync(runId, TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        var lease = await world.ColumnTextAsync("lease_until");

        var deferred = await Should.ThrowAsync<TaskDeferredException>(() => world.DeliverAsync(runId, TestContext.Current.CancellationToken));

        deferred.Delay.ShouldBeGreaterThan(TimeSpan.FromMinutes(3));
        deferred.Delay.ShouldBeLessThan(TimeSpan.FromMinutes(6));
        source.Calls.Count.ShouldBe(1);
        (await world.CountAsync("tracker_item")).ShouldBe(0);
        (await world.ColumnTextAsync("run_state")).ShouldBe("running");
        (await world.ColumnTextAsync("lease_until")).ShouldBe(lease);

        release.SetResult(true);
        await first.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        source.Calls.Count.ShouldBe(1);
        (await world.VersionsOfAsync("S1")).ShouldBe(1);
        (await world.CountAsync("tracker_item")).ShouldBe(1);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task TokenSourceNeedsReauth_FailsTheRun_AndMakesZeroProviderCalls()
    {
        var source = new SyncFakeSource();
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear };
        tokens.Script(new TrackerTokenResult.NeedsReauth());
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(Filter());

        await world.SyncAsync();

        source.Calls.ShouldBeEmpty();
        tokens.Calls.Count.ShouldBe(1);
        tokens.Calls[0].Rejected.ShouldBeNull();
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("needs_reauth");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task ProviderUnauthorized_RefreshNeedsReauth_FailsTheRun_WithNoFurtherProviderCalls()
    {
        // Removing the needs_reauth stop lets the scan ask the provider again after the refused refresh.
        var source = new SyncFakeSource();
        source.Pages[Start] = new ImportPageResult.Failed("unauthorized");
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear };
        tokens.Script(
            new TrackerTokenResult.Usable(TrackerProvider.Linear, "token-1"),
            new TrackerTokenResult.NeedsReauth());
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(Filter());

        await world.SyncAsync();

        source.Calls.Count.ShouldBe(1);
        source.Calls[0].Token.ShouldBe("token-1");
        tokens.Calls.Count.ShouldBe(2);
        tokens.Calls[0].Rejected.ShouldBeNull();
        tokens.Calls[1].Rejected.ShouldBe("token-1");
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("needs_reauth");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task ProviderUnauthorized_WithANewToken_ContinuesFromTheCheckpoint()
    {
        var source = new SyncFakeSource();
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = new ImportPageResult.Failed("unauthorized");
        source.Intercept = (call, _) =>
        {
            if (call.Token == "token-2")
            {
                source.Pages["page-2"] = PageOf(null, Issue("B2", TrackerItemKind.Bug));
            }

            return Task.CompletedTask;
        };
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear };
        tokens.Script(
            new TrackerTokenResult.Usable(TrackerProvider.Linear, "token-1"),
            new TrackerTokenResult.Usable(TrackerProvider.Linear, "token-2"));
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(Filter());

        await world.SyncAsync();

        source.Calls.Select(call => (call.Token, call.Cursor)).ShouldBe(
        [
            ("token-1", (string?)null),
            ("token-1", "page-2"),
            ("token-2", "page-2"),
        ]);
        tokens.Calls.Count.ShouldBe(2);
        tokens.Calls[0].Rejected.ShouldBeNull();
        tokens.Calls[1].Rejected.ShouldBe("token-1");
        (await world.CountAsync("tracker_item")).ShouldBe(2);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("");
    }

    [Fact]
    public async Task DisconnectMidRun_StopsTheRun_AndItsRemainingPageWritesNothing()
    {
        var source = new SyncFakeSource();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = PageOf(null, Issue("B2", TrackerItemKind.Bug));
        source.Intercept = async (call, _) =>
        {
            if (call.Cursor == "page-2")
            {
                await world.DisconnectAsync();
            }
        };

        await world.SyncAsync();

        source.Calls.Count.ShouldBe(2);
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(0);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("disconnected");
        (await world.ConnectionStateAsync()).ShouldBe("disconnected");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
    }
}
