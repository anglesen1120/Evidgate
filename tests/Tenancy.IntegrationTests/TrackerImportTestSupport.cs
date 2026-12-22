using System.Collections.Concurrent;
using System.Net.Http.Headers;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.TrackerTestSupport;

namespace Tenancy.IntegrationTests;

/// <summary>One read the import service asked of the provider source.</summary>
/// <param name="Token">The access token the service passed in.</param>
/// <param name="Cursor">The cursor of the page asked for.</param>
/// <param name="Filter">The selection.</param>
/// <param name="At">The fake clock when the call arrived.</param>
internal sealed record FetchCall(string Token, string? Cursor, TrackerImportFilter Filter, DateTimeOffset At);

/// <summary>
/// A provider source that answers from a script and records every call. It reaches no network and holds no credential of
/// its own, so a test sees exactly what the import service asked for.
/// </summary>
internal sealed class FakeImportSource(TrackerProvider provider = TrackerProvider.Linear) : ITrackerImportSource
{
    internal const string Start = "start";

    private readonly ConcurrentQueue<FetchCall> _calls = new();
    private int _listCalls;

    /// <summary>The page a cursor answers (<see cref="Start"/> for the first page).</summary>
    public Dictionary<string, ImportPageResult> Pages { get; } = new(StringComparer.Ordinal);

    /// <summary>Answers consumed before <see cref="Pages"/>, one per call.</summary>
    public ConcurrentQueue<ImportPageResult> Script { get; } = new();

    public IReadOnlyList<TrackerResource>? Resources { get; set; } = [new TrackerResource("team-1", "Team One")];

    /// <summary>The fake clock stamped on each call; may be null.</summary>
    public TimeProvider? Clock { get; set; }

    /// <summary>Runs after a page was chosen and before it is returned (a test advances the clock here).</summary>
    public Action? OnFetch { get; set; }

    public TrackerProvider Provider => provider;

    public IReadOnlyList<FetchCall> Calls => [.. _calls];

    public int ListCalls => Volatile.Read(ref _listCalls);

    /// <summary>Every call of either kind: what a refused request must leave at zero.</summary>
    public int AllCalls => Calls.Count + ListCalls;

    public Task<IReadOnlyList<TrackerResource>?> ListResourcesAsync(string accessToken, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _listCalls);

        return Task.FromResult(Resources);
    }

    public Task<ImportPageResult> FetchPageAsync(string accessToken, TrackerImportFilter filter, string? cursor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _calls.Enqueue(new FetchCall(accessToken, cursor, filter, Clock?.GetUtcNow() ?? default));

        ImportPageResult answer = Script.TryDequeue(out var scripted)
            ? scripted
            : Pages.TryGetValue(cursor ?? Start, out var page) ? page : new ImportPageResult.Failed("unavailable");
        OnFetch?.Invoke();

        return Task.FromResult(answer);
    }

    internal static ImportedIssue Issue(
        string id,
        TrackerItemKind kind = TrackerItemKind.Story,
        string? parent = null,
        string? body = null,
        params string[] criteria) =>
        new(id, $"KEY-{id}", kind, $"Title of {id}", body ?? $"Body of {id}.", $"https://tracker.example.test/{id}", parent, criteria);

    internal static ImportPageResult.Page PageOf(string? next, params ImportedIssue[] issues) => new(issues, next);
}

/// <summary>One request for an access token; the fake source answers without touching a connection row.</summary>
internal sealed record TokenCall(Guid OrgId, Guid ProjectId, Guid ConnectionId, string? Rejected);

/// <summary>
/// A token source that answers from a queue and records every request. Tests use it to show the import, preview and
/// resource routes ask it instead of reading a stored token, and how its refusals map to responses.
/// </summary>
internal sealed class FakeTokenSource : ITrackerTokenSource
{
    private readonly ConcurrentQueue<TrackerTokenResult> _script = new();
    private readonly ConcurrentQueue<TokenCall> _calls = new();

    public TrackerProvider Provider { get; init; } = TrackerProvider.Linear;

    public string Token { get; set; } = TrackerImportWorld.AccessCanary;

    public IReadOnlyList<TokenCall> Calls => [.. _calls];

    public void Script(params TrackerTokenResult[] results)
    {
        foreach (var result in results)
        {
            _script.Enqueue(result);
        }
    }

    public Task<TrackerTokenResult> GetAsync(
        Guid orgId, Guid projectId, Guid connectionId, string? rejectedToken, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new TokenCall(orgId, projectId, connectionId, rejectedToken));
        cancellationToken.ThrowIfCancellationRequested();
        TrackerTokenResult answer = _script.TryDequeue(out var scripted)
            ? scripted
            : new TrackerTokenResult.Usable(Provider, Token);
        return Task.FromResult(answer);
    }
}

/// <summary>
/// One real host (real tenant resolution and permission evaluation; a header stands in for the session) whose provider
/// sources are replaced by one <see cref="FakeImportSource"/>, with a live connection of the world's project to import
/// through.
/// </summary>
internal sealed class TrackerImportWorld : IAsyncDisposable
{
    /// <summary>The access token of the seeded connection: it must never leave the import service.</summary>
    internal const string AccessCanary = "canary-import-access-token-0001";

    private readonly WaitRecordingClock _recorder;

    private TrackerImportWorld(
        RequirementTestWorld world, FakeImportSource source, FakeTokenSource tokens, CapturingLoggerProvider logs, FakeTimeProvider clock,
        WaitRecordingClock recorder, Guid connection)
    {
        World = world;
        Source = source;
        Tokens = tokens;
        Logs = logs;
        Clock = clock;
        _recorder = recorder;
        Connection = connection;
    }

    public RequirementTestWorld World { get; }

    public FakeImportSource Source { get; }

    public FakeTokenSource Tokens { get; }

    public CapturingLoggerProvider Logs { get; }

    /// <summary>The clock the import service waits and measures its deadline on (when the world was started with one).</summary>
    public FakeTimeProvider Clock { get; }

    public Guid Connection { get; }

    public HttpClient Client => World.Client;

    public Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: World.User, orgHeader: World.Org);

    /// <summary>A service token of the world's project holding only the listed permissions.</summary>
    public Action<HttpRequestHeaders> Service(params string[] permissions) =>
        TenancyApiFactory.Resolved(serviceOrg: World.Org, serviceProject: World.Project, servicePermissions: permissions);

    /// <summary>
    /// Starts the host. <paramref name="limits"/> narrows the service's bounds; the service then runs on a recording fake
    /// clock, so a throttle wait or a deadline needs no real time and every wait is observable (see <see cref="Waits"/>).
    /// </summary>
    internal static async Task<TrackerImportWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TrackerImportLimits? limits = null,
        TrackerProvider provider = TrackerProvider.Linear,
        DateTimeOffset? tokenExpiresAt = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var source = new FakeImportSource(provider);
        var tokens = new FakeTokenSource { Provider = provider };
        var logs = new CapturingLoggerProvider();
        var clock = TrackerTestSupport.Clock();
        source.Clock = clock;
        var recorder = new WaitRecordingClock(clock, limits?.Deadline ?? TimeSpan.Zero);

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
                if (limits is not null)
                {
                    services.AddScoped(sp => ActivatorUtilities.CreateInstance<TrackerImportService>(sp, recorder, limits));
                }
            });
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("acme"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("checkout"));
        var other = await CreateProjectAsync(client, user, org, Unique.Slug("billing"));
        var world = new RequirementTestWorld(api, client, fixture, database, user, org, project, other);

        var created = await world.CreatedAsync(
            clock,
            NewConnection(world, provider, AccessCanary, "refresh-canary-import-0001") with { ExpiresAt = tokenExpiresAt });

        return new TrackerImportWorld(world, source, tokens, logs, clock, recorder, created.Id);
    }

    public string RoutePrefix(Guid? project = null, Guid? connection = null) =>
        $"/v1/projects/{project ?? World.Project}/tracker-connections/{connection ?? Connection}";

    internal Task<ApiAnswer> ResourcesAsync(Action<HttpRequestHeaders>? caller = null, Guid? project = null, Guid? connection = null) =>
        Client.SendAsync(HttpMethod.Get, $"{RoutePrefix(project, connection)}/resources", caller ?? Admin);

    internal Task<ApiAnswer> PreviewAsync(object? body = null, Action<HttpRequestHeaders>? caller = null, Guid? project = null, Guid? connection = null) =>
        Client.SendAsync(HttpMethod.Post, $"{RoutePrefix(project, connection)}/import-preview", caller ?? Admin, body ?? Selection());

    internal Task<ApiAnswer> ImportAsync(object? body = null, Action<HttpRequestHeaders>? caller = null, Guid? project = null, Guid? connection = null) =>
        Client.SendAsync(HttpMethod.Post, $"{RoutePrefix(project, connection)}/import", caller ?? Admin, body ?? Selection());

    /// <summary>The smallest valid selection: one offered team.</summary>
    internal static object Selection(string? cursor = null) => new { resource_id = "team-1", cursor };

    /// <summary>Counts rows of a tenant table of the world's org.</summary>
    internal Task<long> CountAsync(string table, string condition = "true") =>
        World.Fixture.ScalarAsync<long>(
            World.Database,
            $"select count(*) from public.{table} where org_id = '{World.Org:D}' and {condition}");

    /// <summary>A scalar subquery for the id of the org's requirement with this external reference (the shared database holds other orgs).</summary>
    internal string RequirementOf(string externalRef) =>
        $"(select id from public.requirement where org_id = '{World.Org:D}' and external_ref = '{externalRef}')";

    internal async Task<IReadOnlyList<Guid>> RequirementIdsAsync() =>
        await World.Fixture.ColumnAsync<Guid>(World.Database,
            $"select id from public.requirement where org_id = '{World.Org:D}' order by id");

    /// <summary>Every audit string of the org: what a sink or an auditor could read back.</summary>
    internal async Task<IReadOnlyList<string>> AuditTextAsync() =>
        await World.Fixture.ColumnAsync<string>(
            World.Database,
            $"""
            select concat_ws('|', actor_id, action, object_type, object_id, request_id, trace_id, metadata::text)
              from public.audit_log where org_id = '{World.Org:D}'
            """);

    /// <summary>The delay of every throttle wait the service registered, in order.</summary>
    internal IReadOnlyList<TimeSpan> Waits => _recorder.Waits;

    public async ValueTask DisposeAsync() => await World.DisposeAsync();
}

/// <summary>
/// A clock over a fake one that records the delay of every short timer and fires it at once by advancing the fake clock by
/// exactly that delay. A throttle wait therefore takes no real time, and its length is read back instead of inferred from
/// elapsed time. The run's own deadline timer (<paramref name="deadline"/>) is left alone.
/// </summary>
/// <param name="inner">The fake clock that keeps the time.</param>
/// <param name="deadline">The deadline the service was given, so its timer is not mistaken for a wait.</param>
internal sealed class WaitRecordingClock(FakeTimeProvider inner, TimeSpan deadline) : TimeProvider
{
    private readonly ConcurrentQueue<TimeSpan> _waits = new();

    public IReadOnlyList<TimeSpan> Waits => [.. _waits];

    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

    public override long GetTimestamp() => inner.GetTimestamp();

    public override long TimestampFrequency => inner.TimestampFrequency;

    public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

    // Task.Delay and CancellationTokenSource create their timer idle and arm it with Change, so both paths are observed.
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new RecordedTimer(inner.CreateTimer(callback, state, dueTime, period), this);
        Observe(dueTime, period);

        return timer;
    }

    private void Observe(TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime <= TimeSpan.Zero || dueTime == deadline || period != Timeout.InfiniteTimeSpan)
        {
            return;
        }

        _waits.Enqueue(dueTime);

        // The timer is already armed, so the advance fires exactly this one.
        _ = Task.Run(() => inner.Advance(dueTime));
    }

    private sealed class RecordedTimer(ITimer timer, WaitRecordingClock owner) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            var changed = timer.Change(dueTime, period);
            owner.Observe(dueTime, period);

            return changed;
        }

        public void Dispose() => timer.Dispose();

        public ValueTask DisposeAsync() => timer.DisposeAsync();
    }
}
