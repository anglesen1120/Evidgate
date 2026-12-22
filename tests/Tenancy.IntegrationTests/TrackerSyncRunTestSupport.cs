using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Tenancy.IntegrationTests.FakeImportSource;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.TrackerTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>One page read the sync run asked of its provider source.</summary>
internal sealed record SyncCall(string Token, string? Cursor, TrackerImportFilter Filter);

/// <summary>
/// A provider source for sync runs that answers from pages and lets a test pause, throw or mutate the world before the
/// answer is returned (outside any database transaction), and optionally records when each call arrived.
/// </summary>
internal sealed class SyncFakeSource(TrackerProvider provider = TrackerProvider.Linear) : ITrackerImportSource
{
    private readonly List<SyncCall> _calls = [];
    private readonly List<TimeSpan> _callTimes = [];
    private readonly Stopwatch _timing = new();
    private readonly object _gate = new();

    /// <summary>The page a cursor answers (<see cref="FakeImportSource.Start"/> for the first page).</summary>
    public Dictionary<string, ImportPageResult> Pages { get; } = new(StringComparer.Ordinal);

    /// <summary>Runs after the call was recorded and before its page is chosen; may await, mutate rows or throw.</summary>
    public Func<SyncCall, CancellationToken, Task>? Intercept { get; set; }

    public TrackerProvider Provider => provider;

    public IReadOnlyList<SyncCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>Starts a stopwatch and clears the recorded call arrival times.</summary>
    public void BeginTiming()
    {
        lock (_gate)
        {
            _callTimes.Clear();
            _timing.Restart();
        }
    }

    /// <summary>When each call arrived after <see cref="BeginTiming"/>; interval i to i+1 covers page i's sink and the next fetch.</summary>
    public IReadOnlyList<TimeSpan> CallTimes
    {
        get
        {
            lock (_gate)
            {
                return [.. _callTimes];
            }
        }
    }

    public Task<IReadOnlyList<TrackerResource>?> ListResourcesAsync(string accessToken, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<TrackerResource>?>([new TrackerResource("team-1", "Team One")]);

    public async Task<ImportPageResult> FetchPageAsync(
        string accessToken, TrackerImportFilter filter, string? cursor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = new SyncCall(accessToken, cursor, filter);
        lock (_gate)
        {
            _calls.Add(call);
            if (_timing.IsRunning)
            {
                _callTimes.Add(_timing.Elapsed);
            }
        }

        if (Intercept is not null)
        {
            await Intercept(call, cancellationToken).ConfigureAwait(false);
        }

        return Pages.TryGetValue(cursor ?? Start, out var page) ? page : new ImportPageResult.Failed("unavailable");
    }
}

/// <summary>The run bounds the job is built with; tests narrow one run's limits without restarting the host.</summary>
internal sealed class SyncLimitsHolder(TrackerImportLimits value)
{
    public TrackerImportLimits Value { get; set; } = value;
}

/// <summary>
/// One real host for a sync run: the provider source and token source are fake, the tracker import writer, page unit,
/// runner, sync store and sync job are the real ones, and a live active connection exists for the world's project.
/// </summary>
internal sealed class TrackerSyncWorld : IAsyncDisposable
{
    private TrackerSyncWorld(
        RequirementTestWorld world,
        FakeTokenSource tokens,
        CapturingLoggerProvider logs,
        SyncLimitsHolder holder,
        Guid connection)
    {
        World = world;
        Tokens = tokens;
        Logs = logs;
        Holder = holder;
        Connection = connection;
    }

    public RequirementTestWorld World { get; }

    public Guid Org => World.Org;

    public Guid Project => World.Project;

    public Guid Connection { get; }

    public FakeTokenSource Tokens { get; }

    public CapturingLoggerProvider Logs { get; }

    public SyncLimitsHolder Holder { get; }

    public PostgresTenancyFixture Fixture => World.Fixture;

    public string Database => World.Database;

    internal static async Task<TrackerSyncWorld> StartAsync(
        PostgresTenancyFixture fixture,
        ITrackerImportSource source,
        FakeTokenSource? tokens = null,
        TrackerImportLimits? limits = null,
        TrackerProvider provider = TrackerProvider.Linear)
    {
        var database = await fixture.SharedDatabaseAsync();
        var clock = Clock();
        tokens ??= new FakeTokenSource { Provider = provider };
        var logs = new CapturingLoggerProvider();
        var holder = new SyncLimitsHolder(limits ?? new TrackerImportLimits { Deadline = TimeSpan.FromSeconds(240) });
        var api = TenancyApiFactory.RealResolver(
            fixture.AppConnectionString(database),
            null,
            services =>
            {
                services.RemoveAll<ITrackerImportSource>();
                services.AddSingleton<ITrackerImportSource>(source);
                services.RemoveAll<ITrackerTokenSource>();
                services.AddSingleton<ITrackerTokenSource>(tokens);
                services.AddLogging(logging => logging.AddProvider(logs));
                services.TryAddScoped<TrackerSyncRunStore>();
                services.AddSingleton(holder);
                services.AddScoped(serviceProvider => ActivatorUtilities.CreateInstance<TrackerSyncJob>(serviceProvider, holder.Value));
                services.AddSingleton<TrackerSyncTaskHandler>();
            });
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("acme"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("checkout"));
        var other = await CreateProjectAsync(client, user, org, Unique.Slug("billing"));
        var world = new RequirementTestWorld(api, client, fixture, database, user, org, project, other);
        var created = await world.CreatedAsync(
            clock,
            NewConnection(world, provider, TrackerImportWorld.AccessCanary, "refresh-canary-import-0001"));
        return new TrackerSyncWorld(world, tokens, logs, holder, created.Id);
    }

    /// <summary>Stores the selection the connection is synced with, as a manual import would.</summary>
    internal async Task SelectAsync(TrackerImportFilter filter)
    {
        var selection = TrackerSelection.Of(filter);
        var json = selection.Json.Replace("'", "''", StringComparison.Ordinal);
        await Fixture.ExecuteAsync(Database, $"""
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values ('{Org:D}', '{Project:D}', '{Connection:D}', '{json}'::jsonb, '{selection.Hash}', now())
            on conflict (org_id, connection_id) do update
               set selection = excluded.selection, selection_hash = excluded.selection_hash
            """);
    }

    /// <summary>Queues this connection's run as the sync request table would; returns its run id.</summary>
    internal async Task<Guid> QueueAsync(string trigger = "manual")
    {
        var runId = Guid.CreateVersion7();
        await Fixture.ExecuteAsync(Database, $"""
            update public.tracker_sync
               set run_state = 'queued', run_id = '{runId:D}', run_trigger = '{trigger}',
                   lease_until = now() + interval '15 minutes'
             where org_id = '{Org:D}' and project_id = '{Project:D}' and connection_id = '{Connection:D}'
            """);
        return runId;
    }

    internal async Task DeliverAsync(Guid runId)
    {
        var handler = World.Api.Services.GetRequiredService<TrackerSyncTaskHandler>();
        await handler.HandleAsync(
            new TrackerSyncPayload(Org, Project, Connection, runId), Org, TestContext.Current.CancellationToken);
    }

    internal async Task<Guid> SyncAsync()
    {
        var runId = await QueueAsync();
        await DeliverAsync(runId);
        return runId;
    }

    /// <summary>Expires the crashed run's lease and delivers the same task again, as a queue retry would.</summary>
    internal async Task RedeliverInterruptedAsync(Guid runId)
    {
        await Fixture.ExecuteAsync(Database, $"""
            update public.tracker_sync set lease_until = now() - interval '1 minute'
             where org_id = '{Org:D}' and connection_id = '{Connection:D}'
               and run_id = '{runId:D}' and run_state = 'running'
            """);
        await DeliverAsync(runId);
    }

    internal Task DisconnectAsync() => Fixture.ExecuteAsync(Database, $"""
        update public.tracker_connection
           set state = 'disconnected', access_token_cipher = null, refresh_token_cipher = null, disconnected_at = now()
         where org_id = '{Org:D}' and project_id = '{Project:D}' and id = '{Connection:D}'
        """);

    /// <summary>Every non-selection column of the sync row as text (the selection is allowed to hold filter text).</summary>
    internal Task<string> SyncRowTextAsync() => Fixture.ScalarAsync<string>(Database, $"""
        select concat_ws('|',
            coalesce(run_id::text, ''), run_state, coalesce(run_trigger, ''), coalesce(lease_until::text, ''),
            next_sync_at::text, coalesce(scan_started_at::text, ''), coalesce(scan_cursor, ''),
            scan_pending::text, scan_counts::text, last_counts::text,
            coalesce(last_outcome, ''), coalesce(last_reason, ''),
            coalesce(last_finished_at::text, ''), coalesce(last_completed_at::text, ''))
          from public.tracker_sync
         where org_id = '{Org:D}' and connection_id = '{Connection:D}'
        """);

    internal Task<string> ColumnTextAsync(string column) =>
        Fixture.ScalarAsync<string>(Database, $"""
            select coalesce({column}::text, '')
              from public.tracker_sync
             where org_id = '{Org:D}' and connection_id = '{Connection:D}'
            """);

    internal async Task<DateTimeOffset> NextSyncAtAsync() =>
        DateTimeOffset.Parse(await ColumnTextAsync("next_sync_at"), CultureInfo.InvariantCulture);

    /// <summary>A JSON count object of the sync row (<c>last_counts</c> or <c>scan_counts</c>).</summary>
    internal async Task<JsonElement> CountsAsync(string column)
    {
        using var document = JsonDocument.Parse(await ColumnTextAsync(column));
        return document.RootElement.Clone();
    }

    internal async Task<bool> IsRemovedAsync(string providerId) =>
        (await Fixture.ScalarAsync<string>(Database, $"""
            select coalesce(removed_at::text, '')
              from public.tracker_item
             where org_id = '{Org:D}' and project_id = '{Project:D}'
               and connection_id = '{Connection:D}' and provider_id = '{providerId}'
            """)).Length > 0;

    internal Task<long> CountAsync(string table, string condition = "true") =>
        Fixture.ScalarAsync<long>(Database, $"select count(*) from public.{table} where org_id = '{Org:D}' and {condition}");

    /// <summary>Versions of the user-story requirement of the tracker item with this provider id.</summary>
    internal Task<long> VersionsOfAsync(string providerId) => Fixture.ScalarAsync<long>(Database, $"""
        select count(*)
          from public.requirement_version v
          join public.requirement r on r.org_id = v.org_id and r.id = v.requirement_id
          join public.tracker_item i on i.org_id = r.org_id and i.project_id = r.project_id and i.id = r.tracker_item_id
         where v.org_id = '{Org:D}' and r.kind = 'user_story' and i.provider_id = '{providerId}'
        """);

    internal Task<string> ConnectionStateAsync() =>
        Fixture.ScalarAsync<string>(Database,
            $"select state from public.tracker_connection where org_id = '{Org:D}' and id = '{Connection:D}'");

    /// <summary>Every audit string of the org: what a sink or an auditor could read back.</summary>
    internal async Task<IReadOnlyList<string>> AuditTextAsync() =>
        await Fixture.ColumnAsync<string>(
            Database,
            $"""
             select concat_ws('|', actor_id, action, object_type, object_id, request_id, trace_id, metadata::text)
               from public.audit_log where org_id = '{Org:D}'
             """);

    internal IReadOnlyList<string> LogTexts()
    {
        var texts = new List<string>();
        foreach (var entry in Logs.Entries)
        {
            texts.AddRange(entry.Texts);
        }

        return texts;
    }

    public async ValueTask DisposeAsync() => await World.DisposeAsync();
}
