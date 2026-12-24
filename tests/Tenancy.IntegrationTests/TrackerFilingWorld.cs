using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;
using Evidgate.Modules.Authoring.Trackers.Infrastructure;
using Evidgate.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;


/// <summary>
/// One filing test world: the manual-run tenant, a fake clock, the fake provider on every named tracker HTTP client,
/// and routes to connect, file and inspect.
/// </summary>
internal sealed class TrackerFilingWorld : IAsyncDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static readonly string[] ClientNames =
        ["ITrackerProviderClient", "JiraImportSource", "LinearImportSource", "JiraIssueWriter", "LinearIssueWriter"];

    private readonly PostgresTenancyFixture _fixture;

    private TrackerFilingWorld(
        PostgresTenancyFixture fixture, ManualRunWorld world, FakeTrackerProvider provider, FakeTimeProvider clock)
    {
        _fixture = fixture;
        World = world;
        Provider = provider;
        Clock = clock;
        ActiveProject = world.Project;
    }

    public ManualRunWorld World { get; }

    public FakeTrackerProvider Provider { get; }

    public FakeTimeProvider Clock { get; }

    public HttpClient Client => World.Client;

    public Guid Org => World.Org;

    public Guid Project => ActiveProject;

    /// <summary>The project tracker routes address; an automated attempt's run project may differ from the manual one.</summary>
    public Guid ActiveProject { get; set; }

    public Guid Admin => World.Admin;

    public string Database => World.Database;

    public Action<HttpRequestHeaders> As(Guid? user = null) => World.As(user ?? Admin);

    public static async Task<TrackerFilingWorld> StartAsync(
        PostgresTenancyFixture fixture, TenancyHostPool hosts, string? publicBaseUrl = "https://evidgate.test")
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
        var provider = new FakeTrackerProvider();
        provider.SitesByAccess[provider.JiraReadAccess] = "cloud-1";
        provider.SitesByAccess[provider.JiraWriteAccess] = "cloud-1";
        provider.TeamsByAccess[provider.LinearReadAccess] = "team-1";
        provider.TeamsByAccess[provider.LinearWriteAccess] = "team-1";

        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Login:PublicBaseUrl"] = publicBaseUrl,
            ["EVIDGATE:TRACKERS:JIRACLOUD:ClientId"] = "jira-client-id",
            ["EVIDGATE:TRACKERS:JIRACLOUD:RedirectUri"] = "https://evidgate.test/v1/tracker-connections/jira_cloud/callback",
            ["EVIDGATE:TRACKERS:JIRACLOUD:CLIENTSECRET"] = "jira-client-secret",
            ["EVIDGATE:TRACKERS:LINEAR:ClientId"] = "linear-client-id",
            ["EVIDGATE:TRACKERS:LINEAR:RedirectUri"] = "https://evidgate.test/v1/tracker-connections/linear/callback",
            ["EVIDGATE:TRACKERS:LINEAR:CLIENTSECRET"] = "linear-client-secret",
        };

        var world = await ManualRunWorld.StartAsync(fixture, hosts, services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
            foreach (var name in ClientNames)
            {
                services.Configure<HttpClientFactoryOptions>(name, options =>
                    options.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = provider));
            }

            services.TryAddScoped<TrackerSyncRunStore>();
            var syncLimits = new SyncLimitsHolder(new TrackerImportLimits { Deadline = TimeSpan.FromSeconds(240) });
            services.AddSingleton(syncLimits);
            services.AddScoped(sp => ActivatorUtilities.CreateInstance<TrackerSyncJob>(sp, syncLimits.Value));
            services.AddSingleton<TrackerSyncTaskHandler>();
        }, configuration);

        return new TrackerFilingWorld(fixture, world, provider, clock);
    }

    private static string StateOf(string authorizationUrl) =>
        QueryHelpers.ParseQuery(new Uri(authorizationUrl).Query)["state"].ToString();

    /// <summary>Connects through the real consent routes; <paramref name="write"/> also runs the separate write consent.</summary>
    public async Task<Guid> ConnectAsync(TrackerProvider provider, bool write)
    {
        var wire = TrackerProviders.ToWire(provider);
        Provider.WriteScopes = false;
        var authorize = await Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker-connections/{wire}/authorize", As(), null, NewKey());
        authorize.Status.ShouldBe(HttpStatusCode.OK, authorize.ErrorMessage);
        var callback = await Client.SendAsync(
            HttpMethod.Get,
            $"/v1/tracker-connections/{wire}/callback?state={Uri.EscapeDataString(StateOf(authorize.Text("authorization_url")!))}&code=provider-code",
            As());
        callback.Status.ShouldBe(HttpStatusCode.OK, callback.ErrorMessage);
        var connectionId = callback.Id("id");

        if (!write)
        {
            return connectionId;
        }

        Provider.WriteScopes = true;
        var consent = await Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker-connections/{connectionId:D}/write-consent", As(), null, NewKey());
        consent.Status.ShouldBe(HttpStatusCode.OK, consent.ErrorMessage);
        var enabled = await Client.SendAsync(
            HttpMethod.Get,
            $"/v1/tracker-connections/{wire}/callback?state={Uri.EscapeDataString(StateOf(consent.Text("authorization_url")!))}&code=provider-code",
            As());
        enabled.Status.ShouldBe(HttpStatusCode.OK, enabled.ErrorMessage);
        enabled.Body.GetProperty("capabilities").GetProperty("create_issue").GetBoolean().ShouldBeTrue();
        return connectionId;
    }

    public async Task<Guid> ConnectWriteAsync(TrackerProvider provider)
    {
        var id = await ConnectAsync(provider, write: true);
        Provider.ResetRequests();
        return id;
    }

    public async Task<string> StartWriteConsentAsync(Guid connectionId, Guid? user = null)
    {
        var consent = await Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker-connections/{connectionId:D}/write-consent", As(user), null, NewKey());
        consent.Status.ShouldBe(HttpStatusCode.OK, consent.ErrorMessage);
        return StateOf(consent.Text("authorization_url")!);
    }

    public Task<ApiAnswer> CallbackAsync(string wire, string state, string? providerError = null, Guid? user = null) =>
        Client.SendAsync(
            HttpMethod.Get,
            $"/v1/tracker-connections/{wire}/callback?state={Uri.EscapeDataString(state)}&code=provider-code"
            + (providerError is null ? string.Empty : $"&error={Uri.EscapeDataString(providerError)}"),
            As(user));

    public Task<ApiAnswer> WithdrawAsync(Guid connectionId, Guid? user = null) =>
        Client.SendAsync(HttpMethod.Delete, $"/v1/projects/{Project:D}/tracker-connections/{connectionId:D}/write-consent", As(user), null, NewKey());

    /// <summary>Stores the selection the filing planner needs: the connection's own site or team and a project key.</summary>
    public async Task SeedSelectionAsync(Guid connectionId)
    {
        var connection = await World.ScalarAsync<string>(
            $"select coalesce(upstream_resource_id, '') || '|' || provider from public.tracker_connection where id = '{connectionId:D}'");
        var parts = connection.Split('|');
        var provider = parts[1];
        var defaultResource = provider == "linear" ? "team-1" : "cloud-1";
        var resource = parts[0].Length > 0 ? parts[0] : defaultResource;
        var projectRef = provider == "jira_cloud" ? "DEMO" : null;
        var filter = new
        {
            resourceId = resource,
            query = (string?)null,
            projectRef,
            epicRef = (string?)null,
            cycleRef = (string?)null,
            bugLabel = (string?)null,
            acceptanceField = (string?)null,
        };
        var json = JsonSerializer.Serialize(filter, WebJson);
        var hash = "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        await World.ExecuteAsync($"""
            insert into public.tracker_sync (org_id, project_id, connection_id, selection, selection_hash, next_sync_at)
            values ('{Org:D}', '{Project:D}', '{connectionId:D}', '{json.Replace("'", "''", StringComparison.Ordinal)}'::jsonb, '{hash}', now())
            on conflict (org_id, connection_id) do update
              set selection = excluded.selection, selection_hash = excluded.selection_hash
            """);
    }

    public async Task<Guid> CreateFailedManualResultAsync(
        string title, string note, Guid? caseId = null, string status = "failed")
    {
        caseId ??= await World.CreateCaseAsync(World.Item, title);
        var run = await World.CreateRunAsync(new
        {
            name = "Manual failure",
            build_label = "v1.2.3",
            selection = new { case_ids = new[] { caseId.Value } },
            environment_revision_id = World.EnvironmentRevision,
            release_id = World.ActiveRelease,
        });
        run.Status.ShouldBe(HttpStatusCode.Created, run.ErrorMessage);
        var runId = run.Id("run_id");
        var detail = await World.GetRunAsync(runId);
        var runCaseId = detail.Body.GetProperty("cases")[0].GetProperty("run_case_id").GetGuid();
        var appended = await Client.SendAsync(
            HttpMethod.Post, ManualRunWorld.RunPath(runId) + "/results", As(),
            new { run_case_id = runCaseId, status, note }, NewKey());
        appended.Status.ShouldBe(HttpStatusCode.Created, appended.ErrorMessage);
        return appended.Id("result_id");
    }

    public Task<ApiAnswer> PreviewManualAsync(Guid connectionId, Guid resultId, Guid? user = null) =>
        Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker/issues/preview", As(user),
            new { connection_id = connectionId, source = new { manual_result_id = resultId } });

    public Task<ApiAnswer> PreviewAttemptAsync(Guid connectionId, Guid runId, string executionKey, int attemptNo, Guid? user = null) =>
        Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker/issues/preview", As(user),
            new
            {
                connection_id = connectionId,
                source = new { run_id = runId, execution_key = executionKey, attempt_no = attemptNo },
            });

    public async Task<ApiAnswer> FileManualAsync(
        Guid connectionId, Guid resultId, string? contentHash = null, string? key = null, Guid? user = null)
    {
        if (contentHash is null)
        {
            var preview = await PreviewManualAsync(connectionId, resultId, user);
            preview.Status.ShouldBe(HttpStatusCode.OK, preview.ErrorMessage);
            contentHash = preview.Text("content_hash");
        }

        return await Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker/issues", As(user),
            new { connection_id = connectionId, source = new { manual_result_id = resultId }, content_hash = contentHash },
            key ?? NewKey());
    }

    public async Task<ApiAnswer> FileAttemptAsync(
        Guid connectionId, Guid runId, string executionKey, int attemptNo, string contentHash, string? key = null, Guid? user = null) =>
        await Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker/issues", As(user),
            new
            {
                connection_id = connectionId,
                source = new { run_id = runId, execution_key = executionKey, attempt_no = attemptNo },
                content_hash = contentHash,
            },
            key ?? NewKey());

    public async Task<Guid> CreateFilteredManualResultAsync(string note, string status)
    {
        var caseId = await World.CreateCaseAsync(World.Item, "Filtered result " + status);
        return await CreateFailedManualResultAsync("Filtered result", note, caseId, status);
    }

    public Task<ApiAnswer> ReadOperationAsync(Guid operationId, Guid? user = null) =>
        Client.SendAsync(HttpMethod.Get, $"/v1/projects/{Project:D}/tracker/issues/{operationId:D}", As(user));

    public Task<ApiAnswer> ImportAsync(Guid connectionId, string resourceId, Guid? user = null) =>
        Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{Project:D}/tracker-connections/{connectionId:D}/import", As(user),
            new { resource_id = resourceId }, NewKey());

    /// <summary>Seeds one failed automated attempt through the planned-execution seeder; returns its run and key.</summary>
    public async Task<(Guid RunId, string ExecutionKey, int AttemptNo)> SeedFailedAttemptAsync(
        string caseName, string failureMessage, int attemptNo = 1)
    {
        var plan = await PlannedExecutionSeeder.SeedPlanAsync(_fixture, Database, Org, 1);
        var execution = plan.Executions[0];
        var runProject = await ScalarAsync<Guid>($"select project_id from public.run where id = '{plan.RunId:D}'");
        ActiveProject = runProject;

        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(Database));
        await scope.ExecuteAsync(
            """
            insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id)
            values (@id, @org_id, @run_id, 1, 'shard-1')
            """,
            ("id", Guid.CreateVersion7()), ("org_id", Org), ("run_id", plan.RunId));
        await scope.ExecuteAsync(
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            values (@id, @org_id, @run_id, @execution_key, @case_id, @attempt_no, 'failed', 'failed')
            """,
            ("id", Guid.CreateVersion7()), ("org_id", Org), ("run_id", plan.RunId),
            ("execution_key", execution.ExecutionKey), ("case_id", execution.CaseId), ("attempt_no", attemptNo));
        await scope.ExecuteAsync(
            """
            insert into public.event
              (id, org_id, run_id, event_id, producer_id, sequence, execution_key, attempt_no, type,
               normalized_status, payload_hash, payload)
            values (@id, @org_id, @run_id, @event_id, 'shard-1', 1, @execution_key, @attempt_no,
                    'test.finished', 'failed', @payload_hash, @payload::jsonb)
            """,
            ("id", Guid.CreateVersion7()), ("org_id", Org), ("run_id", plan.RunId),
            ("event_id", Guid.CreateVersion7()), ("execution_key", execution.ExecutionKey),
            ("attempt_no", attemptNo), ("payload_hash", "sha256:" + new string('e', 64)),
            ("payload", JsonSerializer.Serialize(new { ext = new { error_summary = failureMessage } })));
        await scope.CommitAsync();

        await ExecuteAsync($"""
            update public.test_case set name = '{caseName.Replace("'", "''", StringComparison.Ordinal)}'
             where org_id = '{Org:D}' and id = '{execution.CaseId:D}'
            """);
        return (plan.RunId, execution.ExecutionKey, attemptNo);
    }

    public static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }

        condition().ShouldBeTrue("the expected request did not arrive");
    }

    /// <summary>Seeds one unsent reservation; the guard accepts only a reserved row with no provider answer.</summary>
    public async Task SeedReservedOperationAsync(
        Guid connectionId, Guid resultId, Guid clientIssueId, string contentHash, DateTimeOffset reservedAt)
    {
        var membership = await ScalarAsync<Guid>($"""
            select id from public.membership
             where org_id = '{Org:D}' and user_id = '{Admin:D}'
             order by created_at limit 1
            """);
        await ExecuteAsync($"""
            insert into public.tracker_issue_operation
              (id, org_id, project_id, connection_id, provider, requested_by_membership_id, manual_result_id,
               client_issue_id, target_resource_id, content_hash, evidence_url, state, reserved_at, created_at, updated_at)
            values ('{clientIssueId:D}', '{Org:D}', '{Project:D}', '{connectionId:D}', 'linear',
                    '{membership:D}', '{resultId:D}', '{clientIssueId:D}', 'team-1', '{contentHash}',
                    'https://evidgate.test/e/1', 'reserved', '{reservedAt:O}', '{reservedAt:O}', '{reservedAt:O}')
            """);
    }

    public async Task SeedRateLimitAsync(string key)
    {
        var escaped = key.Replace("'", "''", StringComparison.Ordinal);
        for (var i = 0; i < 30; i++)
        {
            var allowed = await ScalarAsync<bool>($"""
                select allowed from evidgate_resolve.rate_limit_acquire(
                    'tracker_filing', sha256(convert_to('{escaped}', 'UTF8')), 30, 3600, 50000, 1)
                """);
            allowed.ShouldBeTrue("seeded budget entry was refused");
        }
    }

    public async Task<Guid> QueueSyncAsync(Guid connectionId)
    {
        var runId = Guid.CreateVersion7();
        await ExecuteAsync($"""
            update public.tracker_sync
               set run_state = 'queued', run_id = '{runId:D}', run_trigger = 'manual',
                   lease_until = now() + interval '15 minutes'
             where org_id = '{Org:D}' and project_id = '{Project:D}' and connection_id = '{connectionId:D}'
            """);
        return runId;
    }

    public async Task DeliverSyncAsync(Guid connectionId, Guid runId)
    {
        var handler = World.Api.Services.GetRequiredService<TrackerSyncTaskHandler>();
        await handler.HandleAsync(
            new TrackerSyncPayload(Org, Project, connectionId, runId), Org, TestContext.Current.CancellationToken);
    }

    public Task<long> CountAsync(string table, string where) =>
        World.ScalarAsync<long>($"select count(*) from public.{table} where org_id = '{Org:D}' and {where}");

    public Task<T> ScalarAsync<T>(string sql) => World.ScalarAsync<T>(sql);

    public Task ExecuteAsync(string sql) => World.ExecuteAsync(sql);

    public async Task<string> AuditTextAsync()
    {
        var rows = await World.ScalarAsync<string?>(
            $"select coalesce(string_agg(audit_log::text, ' '), '') from public.audit_log where org_id = '{Org:D}'")
            .ConfigureAwait(false);
        return rows ?? string.Empty;
    }

    public ValueTask DisposeAsync() => World.DisposeAsync();
}
