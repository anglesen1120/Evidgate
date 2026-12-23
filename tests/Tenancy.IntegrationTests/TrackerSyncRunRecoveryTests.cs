using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Microsoft.Extensions.Logging;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The sync run's failure and refusal paths over the real host: an interrupted run returns to queued for the
/// redelivery, the claim's lease stamp supersedes an older attempt, a contended finish defers, a selection saved
/// during the run stops it, and a forbidden answer or a refused stale token leaves the connection alone.
/// </summary>
[Trait("Category", "Docker")]
public sealed class TrackerSyncRunRecoveryTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    private readonly PostgresTenancyFixture _fixture;

    public TrackerSyncRunRecoveryTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    private static TrackerImportFilter Filter(string resource = "team-1") =>
        new(resource, null, null, null, null, null, null);

    [Fact]
    public async Task CancelledMidScan_ReturnsTheRunToQueued_AndTheRedeliveryCompletesFromTheCheckpoint()
    {
        var source = new SyncFakeSource();
        var page2Calls = 0;
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = PageOf(null, Issue("B2", TrackerItemKind.Bug));
        var runId = await world.QueueAsync();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        source.Intercept = async (call, _) =>
        {
            if (call.Cursor == "page-2" && Interlocked.Increment(ref page2Calls) == 1)
            {
                await caller.CancelAsync();
                throw new OperationCanceledException(caller.Token);
            }
        };

        await Should.ThrowAsync<OperationCanceledException>(() => world.DeliverAsync(runId, caller.Token));

        (await world.ColumnTextAsync("run_state")).ShouldBe("queued");
        (await world.ColumnTextAsync("run_id")).ShouldBe(runId.ToString("D"));
        (await world.ColumnTextAsync("scan_cursor")).ShouldBe("page-2");
        (await world.ColumnTextAsync("scan_started_at")).ShouldNotBe("");
        (await world.CountsAsync("scan_counts")).GetProperty("read").GetInt32().ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(0);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("");

        var callsBeforeRetry = source.Calls.Count;
        await world.DeliverAsync(runId, TestContext.Current.CancellationToken);

        source.Calls.Skip(callsBeforeRetry).Select(call => call.Cursor).ShouldBe(["page-2"]);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(1);
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task CheckpointWithNoCursor_IsNotResumed_AndTheScanStartsBesideIt()
    {
        // Removing the cursor guard keeps the stored read count and resumes a scan that has no next page.
        var source = new SyncFakeSource();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        var hash = TrackerSelection.Of(Filter()).Hash;
        await world.Fixture.ExecuteAsync(world.Database, $"""
            update public.tracker_sync
               set scan_started_at = now() - interval '1 hour',
                   scan_cursor = null,
                   scan_pending = '[]'::jsonb,
                   scan_counts = jsonb_build_object('read', 5, 'sel', '{hash}')
             where org_id = '{world.Org:D}' and connection_id = '{world.Connection:D}'
            """);
        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));

        await world.SyncAsync();

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.CountsAsync("last_counts")).GetProperty("read").GetInt32().ShouldBe(1);
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.ColumnTextAsync("scan_started_at")).ShouldBe("");
    }

    [Fact]
    public async Task LeaseExpiredRedelivery_WhileTheOldAttemptIsBlocked_SupersedesTheOldAttempt()
    {
        var source = new SyncFakeSource();
        var oldEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newMidScan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var page1Calls = 0;
        var page2Calls = 0;
        source.Intercept = async (call, _) =>
        {
            if (call.Cursor is null)
            {
                if (Interlocked.Increment(ref page1Calls) == 1)
                {
                    oldEntered.TrySetResult();
                    await oldRelease.Task.WaitAsync(Wait, CancellationToken.None);
                }

                return;
            }

            if (Interlocked.Increment(ref page2Calls) == 1)
            {
                newMidScan.TrySetResult();
                await newRelease.Task.WaitAsync(Wait, CancellationToken.None);
            }
        };
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf("page-2", Issue("B1", TrackerItemKind.Bug));
        source.Pages["page-2"] = PageOf(null, Issue("B2", TrackerItemKind.Bug));
        var runId = await world.QueueAsync();

        var ct = TestContext.Current.CancellationToken;
        var oldAttempt = world.DeliverAsync(runId, ct);
        await oldEntered.Task.WaitAsync(Wait, ct);
        await world.Fixture.ExecuteAsync(world.Database, $"""
            update public.tracker_sync set lease_until = now() - interval '1 minute'
             where org_id = '{world.Org:D}' and connection_id = '{world.Connection:D}'
               and run_id = '{runId:D}' and run_state = 'running'
            """);
        var newAttempt = Task.Run(() => world.DeliverAsync(runId, ct), ct);
        await newMidScan.Task.WaitAsync(Wait, ct);
        var lease = await world.ColumnTextAsync("lease_until");

        oldRelease.TrySetResult();
        await oldAttempt.WaitAsync(Wait, ct);

        // The old attempt's fence refused its page: nothing written, and the row still belongs to the new claim.
        (await world.ColumnTextAsync("run_state")).ShouldBe("running");
        (await world.ColumnTextAsync("run_id")).ShouldBe(runId.ToString("D"));
        (await world.ColumnTextAsync("lease_until")).ShouldBe(lease);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("");
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(0);

        newRelease.TrySetResult();
        await newAttempt.WaitAsync(Wait, ct);

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("");
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(1);
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task ContendedFinish_DefersThirtySeconds_AndReleasesTheRunForTheRedelivery()
    {
        var source = new SyncFakeSource();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source);
        await world.SelectAsync(Filter());
        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug), Issue("B2", TrackerItemKind.Bug));
        await world.SyncAsync();
        (await world.CountAsync("tracker_item")).ShouldBe(2);

        source.Pages[Start] = PageOf(null, Issue("B1", TrackerItemKind.Bug));
        var runId = await world.QueueAsync();
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await holder.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using (var lockRow = holder.CreateCommand())
        {
            lockRow.Transaction = transaction;
            lockRow.CommandText = $"""
                select id from public.tracker_item
                 where org_id = @org and project_id = @project and provider_id = 'B2'
                   for no key update
                """;
            lockRow.Parameters.AddWithValue("org", world.Org);
            lockRow.Parameters.AddWithValue("project", world.Project);
            (await lockRow.ExecuteScalarAsync(TestContext.Current.CancellationToken)).ShouldNotBeNull();
        }

        var deferred = await Should.ThrowAsync<TaskDeferredException>(() => world.DeliverAsync(runId, TestContext.Current.CancellationToken));

        deferred.Delay.ShouldBe(TimeSpan.FromSeconds(30));
        (await world.ColumnTextAsync("run_state")).ShouldBe("queued");
        (await world.IsRemovedAsync("B2")).ShouldBeFalse();

        await transaction.RollbackAsync(TestContext.Current.CancellationToken);
        await world.DeliverAsync(runId, TestContext.Current.CancellationToken);

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("completed");
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.IsRemovedAsync("B2")).ShouldBeTrue();
        (await world.CountsAsync("last_counts")).GetProperty("removed").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task FinishContendedTwice_SucceedsOnTheLastAttempt_StoresTheReasonOnceAndCallsTheProviderOnce()
    {
        var source = new SyncFakeSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Intercept = async (_, _) =>
        {
            entered.TrySetResult();
            await proceed.Task.WaitAsync(Wait, CancellationToken.None);
        };
        source.Pages[Start] = new ImportPageResult.Throttled(TimeSpan.FromMinutes(20));
        var signal = new ContentionSignal();
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, signalLogs: signal);
        await world.SelectAsync(Filter());
        var runId = await world.QueueAsync();
        var ct = TestContext.Current.CancellationToken;

        var deliver = world.DeliverAsync(runId, ct);
        await entered.Task.WaitAsync(Wait, ct);
        await using var holder = await _fixture.OpenSuperuserAsync(world.Database);
        await using var transaction = await holder.BeginTransactionAsync(ct);
        await using (var lockRow = holder.CreateCommand())
        {
            lockRow.Transaction = transaction;
            lockRow.CommandText = $"""
                select id from public.tracker_sync
                 where org_id = @org and project_id = @project and connection_id = @connection
                   for update
                """;
            lockRow.Parameters.AddWithValue("org", world.Org);
            lockRow.Parameters.AddWithValue("project", world.Project);
            lockRow.Parameters.AddWithValue("connection", world.Connection);
            (await lockRow.ExecuteScalarAsync(ct)).ShouldNotBeNull();
        }

        proceed.TrySetResult();
        var finished = await Task.WhenAny(deliver, signal.Twice.Task).WaitAsync(Wait, ct);
        finished.ShouldBe(signal.Twice.Task);
        await transaction.RollbackAsync(ct);
        await deliver;

        (await world.ColumnTextAsync("last_outcome")).ShouldBe("partial");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("throttled");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
        source.Calls.Count.ShouldBe(1);
        world.Tokens.Calls.Count.ShouldBe(1);
        (await world.AuditTextAsync())
            .Where(row => row.Contains("tracker.sync.finish", StringComparison.Ordinal))
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task SelectionSavedAwayAndBackDuringTheRun_StopsWithSelectionChanged()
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
                await SaveSelectionAsync(world, Filter("team-2"));
                await SaveSelectionAsync(world, Filter("team-1"));
            }
        };

        await world.SyncAsync();

        source.Calls.Select(call => call.Cursor).ShouldBe([null, "page-2"]);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("partial");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("selection_changed");
        (await world.ColumnTextAsync("scan_started_at")).ShouldBe("");
        (await world.CountAsync("tracker_item", "provider_id = 'B1'")).ShouldBe(1);
        (await world.CountAsync("tracker_item", "provider_id = 'B2'")).ShouldBe(0);
        (await world.IsRemovedAsync("B1")).ShouldBeFalse();
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
    }

    [Fact]
    public async Task ForbiddenSync_FailsWithForbidden_AndLeavesTheTokensAndConnectionAlone()
    {
        var source = new SyncFakeSource();
        source.Pages[Start] = new ImportPageResult.Failed("forbidden");
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear };
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(Filter());

        await world.SyncAsync();

        source.Calls.Count.ShouldBe(1);
        tokens.Calls.Count.ShouldBe(1);
        tokens.Calls[0].Rejected.ShouldBeNull();
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("forbidden");
        (await world.ColumnTextAsync("run_state")).ShouldBe("idle");
        (await world.ConnectionStateAsync()).ShouldBe("active");
        (await HasStoredPairAsync(world)).ShouldBeTrue();
        (await world.AuditTextAsync()).ShouldAllBe(row => !row.Contains("needs_reauth", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SecondUnauthorized_AfterARefreshStoredANewerPair_LeavesTheConnectionActiveWithThatPair()
    {
        var source = new SyncFakeSource();
        source.Pages[Start] = new ImportPageResult.Failed("unauthorized");
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear };
        tokens.Script(
            new TrackerTokenResult.Usable(TrackerProvider.Linear, "token-1"),
            new TrackerTokenResult.Usable(TrackerProvider.Linear, "token-2"));
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(Filter());

        await world.SyncAsync();

        source.Calls.Select(call => call.Token).ShouldBe(["token-1", "token-2"]);
        tokens.Calls.Count.ShouldBe(2);
        tokens.Calls[1].Rejected.ShouldBe("token-1");
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("unavailable");
        (await world.ConnectionStateAsync()).ShouldBe("active");
        (await HasStoredPairAsync(world)).ShouldBeTrue();
        (await world.AuditTextAsync()).ShouldAllBe(row => !row.Contains("needs_reauth", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SecondUnauthorized_WhenTheRefusedTokenIsStillTheStoredOne_MarksTheConnectionNeedsReauth()
    {
        var source = new SyncFakeSource();
        source.Pages[Start] = new ImportPageResult.Failed("unauthorized");
        var tokens = new FakeTokenSource { Provider = TrackerProvider.Linear };
        tokens.Script(
            new TrackerTokenResult.Usable(TrackerProvider.Linear, "token-1"),
            new TrackerTokenResult.Usable(TrackerProvider.Linear, TrackerImportWorld.AccessCanary));
        await using var world = await TrackerSyncWorld.StartAsync(_fixture, source, tokens);
        await world.SelectAsync(Filter());

        await world.SyncAsync();

        source.Calls.Select(call => call.Token).ShouldBe(["token-1", TrackerImportWorld.AccessCanary]);
        (await world.ColumnTextAsync("last_outcome")).ShouldBe("failed");
        (await world.ColumnTextAsync("last_reason")).ShouldBe("unauthorized");
        (await world.ConnectionStateAsync()).ShouldBe("needs_reauth");
        (await HasStoredPairAsync(world)).ShouldBeFalse();
        (await world.AuditTextAsync()).ShouldContain(row => row.Contains("tracker.connection.needs_reauth", StringComparison.Ordinal));
    }

    /// <summary>Completes when the job logged its second contended finish attempt.</summary>
    private sealed class ContentionSignal : ILoggerProvider
    {
        private int _count;

        public TaskCompletionSource Twice { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ILogger CreateLogger(string categoryName) => new SignalLogger(this);

        public void Dispose()
        {
        }

        internal void SawContention()
        {
            if (Interlocked.Increment(ref _count) == 2)
            {
                Twice.TrySetResult();
            }
        }

        private sealed class SignalLogger(ContentionSignal owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (formatter(state, exception).Contains("could not record its finish under contention", StringComparison.Ordinal))
                {
                    owner.SawContention();
                }
            }
        }
    }

    private static async Task SaveSelectionAsync(TrackerSyncWorld world, TrackerImportFilter filter)
    {
        var selection = TrackerSelection.Of(filter);
        var json = selection.Json.Replace("'", "''", StringComparison.Ordinal);
        var sql = TrackerSelectionSql.Save
            .Replace("@org_id", $"'{world.Org:D}'")
            .Replace("@project_id", $"'{world.Project:D}'")
            .Replace("@connection_id", $"'{world.Connection:D}'")
            .Replace("@selection::jsonb", $"'{json}'::jsonb")
            .Replace("@selection_hash", $"'{selection.Hash}'")
            .Replace("@next_sync_at", "now()");
        await world.Fixture.ExecuteAsync(world.Database, sql);
    }

    private static Task<bool> HasStoredPairAsync(TrackerSyncWorld world) =>
        world.Fixture.ScalarAsync<bool>(
            world.Database,
            $"""
             select access_token_cipher is not null and refresh_token_cipher is not null
               from public.tracker_connection
              where org_id = '{world.Org:D}' and id = '{world.Connection:D}'
             """);
}
