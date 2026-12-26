// The world every sweeper test runs on: one tenant on the shared migrated database and its bucket on the shared
// SeaweedFS gateway, a host whose storage and queue seams are the spies, a controllable clock, and the artefact row
// seeder. The sweeper is built the way the Worker builds it (AddEvidenceArtifactSweeps), over the real host's tenant
// scope factory, database, audit trail and store.
using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One tenant, its bucket, the real store seams a sweeper touches, and the row seeder.</summary>
internal sealed record Seeded(Guid ArtifactId, string ObjectKey);

internal sealed class EvidenceSweeperWorld : IAsyncDisposable
{
    private const string ExecutionKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly PostgresTenancyFixture _fixture;
    private readonly SeaweedFsStore _store;
    private readonly CapturingLoggerProvider _logs = new();
    private readonly Dictionary<string, DateTimeOffset> _lastModified = new(StringComparer.Ordinal);

    private EvidenceSweeperWorld(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        TenancyApiFactory host,
        string database,
        Guid org,
        Guid project,
        Guid runId)
    {
        _fixture = fixture;
        _store = store;
        Host = host;
        Database = database;
        Org = org;
        Project = project;
        RunId = runId;
        Clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var services = host.Services;
        Spy = new EvidenceSweeperStorageSpy(
            services.GetRequiredService<IObjectStorage>(),
            services.GetRequiredService<IObjectStorageListing>(),
            services.GetRequiredService<ITenantScopeAccessor>());
        Spy.LastModified = listed => _lastModified.GetValueOrDefault(listed.Key, listed.LastModified);
        Tasks = new EvidenceSweeperTaskRecorder();
        Deleter = new ArtifactDeletion(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDb>(),
            services.GetRequiredService<IAuditTrail>(),
            Spy,
            Clock,
            Logger<ArtifactDeletion>());
        Canary = new ArtifactStoreCanary(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDb>(),
            Spy,
            Logger<ArtifactStoreCanary>());
        Pages = new OrphanSweepPage(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDb>(),
            services.GetRequiredService<IAuditTrail>(),
            Canary,
            Deleter,
            Clock,
            Logger<OrphanSweepPage>());
    }

    public TenancyApiFactory Host { get; }

    public string Database { get; }

    public Guid Org { get; }

    public Guid Project { get; }

    public Guid RunId { get; }

    public FakeTimeProvider Clock { get; }

    public EvidenceSweeperStorageSpy Spy { get; }

    public EvidenceSweeperTaskRecorder Tasks { get; }

    public ArtifactDeletion Deleter { get; }

    public ArtifactStoreCanary Canary { get; }

    public OrphanSweepPage Pages { get; }

    /// <summary>Every log call of the sweeper, the page and the deletion pass so far.</summary>
    public IReadOnlyList<CapturedLog> Logs => _logs.Entries;

    public static async Task<EvidenceSweeperWorld> StartAsync(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        TenancyHostPool hosts,
        string? bucket = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        await using var api = hosts.RealResolver(database);
        Guid user;
        Guid org;
        Guid project;
        using (var setup = api.CreateClient())
        {
            user = Guid.CreateVersion7();
            org = await CreateOrgAsync(setup, user, Unique.Slug("acme"));
            project = await CreateProjectAsync(setup, user, org, Unique.Slug("checkout"));
        }

        var configuration = store.Configuration();
        if (bucket is not null)
        {
            configuration["EVIDGATE:Object:Bucket"] = bucket;
        }

        var principal = RequestPrincipal.Service(projectScope: null, [Permissions.Artifact.Write], credentialId: IngestTestWorld.OwnerId);
        var host = hosts.WithPrincipalConfigured(database, org, project, principal, configuration);
        var runId = await RunRowSeeder.SeedRunAsync(fixture, database, org);
        return new EvidenceSweeperWorld(fixture, store, host, database, org, project, runId);
    }

    /// <summary>The handler over this world's seams, with the switches a test asks for.</summary>
    public OrphanSweepTaskHandler Handler(bool enabled = true, bool dryRun = false)
    {
        var services = Host.Services;
        return new OrphanSweepTaskHandler(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDb>(),
            services.GetRequiredService<IAuditTrail>(),
            Spy,
            Spy,
            Deleter,
            Pages,
            Canary,
            Tasks,
            services.GetRequiredService<IOutboxWriter>(),
            Options.Create(new OrphanSweepOptions { Enabled = enabled, DryRun = dryRun }),
            Clock,
            Logger<OrphanSweepTaskHandler>());
    }

    /// <summary>Runs one sweeper task of this tenant for part 0 of a fresh cycle.</summary>
    public Task RunAsync(bool enabled = true, bool dryRun = false) =>
        RunPartAsync(new OrphanSweepPayload("2026-12-23T03", 0, false, null), enabled, dryRun);

    public Task RunPartAsync(OrphanSweepPayload payload, bool enabled = true, bool dryRun = false) =>
        Handler(enabled, dryRun).HandleAsync(payload, Org, TestContext.Current.CancellationToken).AsTask();

    /// <summary>The continuation the last run enqueued, read back as the worker would.</summary>
    public static OrphanSweepPayload Continuation(TaskEnqueue task)
    {
        using var document = JsonDocument.Parse(task.PayloadJson);
        var root = document.RootElement;
        return new OrphanSweepPayload(
            root.GetProperty("cycle").GetString()!,
            root.GetProperty("part").GetInt32(),
            root.GetProperty("staging").GetBoolean(),
            root.GetProperty("after").GetString());
    }

    /// <summary>The final key a row minted for this tenant and project carries.</summary>
    public string FinalKey(Guid artifactId) => FinalKeyFor(Org, Project, artifactId);

    /// <summary>The final key any tenant's row carries, so a foreign object can be named exactly.</summary>
    public string FinalKeyFor(Guid org, Guid project, Guid artifactId) =>
        ArtifactKeyMinter.Mint(org, project, RunId, ExecutionKey, 1, artifactId);

    /// <summary>Inserts one artifact row as the migration role, with the timestamps and object a case needs.</summary>
    public async Task<Seeded> SeedAsync(
        string state,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? updatedAt = null,
        string? objectKey = null,
        Guid? artifactId = null,
        string? failureCode = null,
        bool storeObject = true,
        Guid? orgId = null)
    {
        var id = artifactId ?? Guid.CreateVersion7();
        var org = orgId ?? Org;
        var key = objectKey ?? FinalKeyFor(org, Project, id);
        var body = "evidence"u8.ToArray();
        var checksum = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body));
        if (storeObject && state is not (ArtifactState.PendingUpload or ArtifactState.Uploaded))
        {
            // Staging keys are written by the test that owns them; every other key is the row's final one.
            await _store.PutAsync(key, body);
        }

        var created = createdAt ?? Clock.GetUtcNow();
        var updated = updatedAt ?? created;
        await _fixture.ExecuteAsync(
            Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, checksum, sensitivity, scan_state, state, bytes, failure_code, created_at, updated_at) values ("
            + $"'{id:D}', '{org:D}', '{Project:D}', '{RunId:D}', '{ExecutionKey}', 1, '{ArtifactKind.RawReport}', "
            + $"'{key}', 'application/xml', '{checksum}', 'normal', 'pending', '{state}', {body.LongLength}, "
            + $"{Quote(failureCode)}, {Timestamp(created)}, {Timestamp(updated)})");
        return new Seeded(id, key);
    }

    /// <summary>Inserts one run-less input artifact row as the migration role, with its input object stored.</summary>
    public async Task<Seeded> SeedInputAsync(
        string state = ArtifactState.Ready,
        DateTimeOffset? createdAt = null,
        Guid? artifactId = null)
    {
        var id = artifactId ?? Guid.CreateVersion7();
        var key = ArtifactKeyMinter.Input(Org, Project, id);
        var body = "input"u8.ToArray();
        var checksum = "sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body));
        await _store.PutAsync(key, body);

        var created = createdAt ?? Clock.GetUtcNow();
        await _fixture.ExecuteAsync(
            Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, checksum, sensitivity, scan_state, state, bytes, failure_code, created_at, updated_at) values ("
            + $"'{id:D}', '{Org:D}', '{Project:D}', null, null, null, '{ArtifactKind.RequirementDocument}', "
            + $"'{key}', 'application/pdf', '{checksum}', 'normal', 'clean', '{state}', {body.LongLength}, null, "
            + $"{Timestamp(created)}, {Timestamp(created)})");
        return new Seeded(id, key);
    }

    public Task<string?> ColumnAsync(string column, Guid artifactId) =>
        _fixture.ScalarAsync<string?>(
            Database,
            $"select {column}::text from public.artifact where id = '{artifactId:D}'");

    public async Task<(string State, string? FailureCode)> RowAsync(Guid artifactId)
    {
        var state = await ColumnAsync("state", artifactId);
        var failure = await ColumnAsync("failure_code", artifactId);
        return (state!, failure);
    }

    public async Task<DateTimeOffset?> AbsentAtAsync(Guid artifactId)
    {
        // Npgsql answers timestamptz as DateTime; the fixture scalar casts directly.
        var at = await _fixture.ScalarAsync<DateTime?>(
            Database,
            $"select object_absent_at from public.artifact where id = '{artifactId:D}'");
        return at is { } value ? new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)) : null;
    }

    /// <summary>Every audit row the sweep wrote, as <c>action|object_id|actor_type/actor_id|reason</c>, in order.</summary>
    public async Task<IReadOnlyList<string>> AuditsAsync()
    {
        var rows = await _fixture.ColumnAsync<string>(
            Database,
            "select action || '|' || coalesce(object_type, '') || '|' || coalesce(object_id, '') || '|' "
            + "|| actor_type || '/' || actor_id || '|' || coalesce(metadata ->> 'reason', '') "
            + $"from public.audit_log where org_id = '{Org:D}' and action like 'artifact.%' order by seq");
        return rows;
    }

    /// <summary>Every text an audit and overflow sink would hold for the sweep's audit rows, concatenated.</summary>
    public async Task<string> AuditTextAsync()
    {
        var rows = await _fixture.ColumnAsync<string>(
            Database,
            "select coalesce(action, '') || ' ' || coalesce(object_type, '') || ' ' || coalesce(object_id, '') || ' ' "
            + "|| coalesce(actor_type, '') || ' ' || coalesce(actor_id, '') || ' ' || coalesce(metadata::text, '') || ' ' "
            + "|| coalesce(request_id, '') || ' ' || coalesce(trace_id, '') "
            + $"from public.audit_log where org_id = '{Org:D}' and action like 'artifact.%'");
        return string.Join('\n', rows);
    }

    public Task<bool> ObjectExistsAsync(string key) => _store.ExistsAsync(key);

    /// <summary>The staging key the sweeper deletes for a rejected upload.</summary>
    public string StagingKey(Guid artifactId) => ArtifactKeyMinter.StagingKey(Org, artifactId);

    /// <summary>Reports <paramref name="lastModified"/> for <paramref name="key"/> when a listing names it.</summary>
    public void Age(string key, DateTimeOffset lastModified) => _lastModified[key] = lastModified;

    /// <summary>Marks a row as already found absent once, at <paramref name="absentAt"/>.</summary>
    public Task SeedMarkedAsync(Guid artifactId, DateTimeOffset absentAt) =>
        _fixture.ExecuteAsync(
            Database,
            $"update public.artifact set object_absent_at = {Timestamp(absentAt)} where id = '{artifactId:D}'");

    /// <summary>Stores an object under a freshly minted key that no row accounts for, aged as given.</summary>
    public async Task<Seeded> SeedOrphanObjectAsync(DateTimeOffset lastModified)
    {
        var id = Guid.CreateVersion7();
        var key = FinalKey(id);
        await _store.PutAsync(key, "orphan"u8.ToArray());
        Age(key, lastModified);
        return new Seeded(id, key);
    }

    public Task PutAsync(string key, byte[] body) => _store.PutAsync(key, body);

    public Task DeleteObjectAsync(string key) => _store.DeleteAsync(key);

    public void Advance(TimeSpan by) => Clock.Advance(by);

    public async Task IfAbsentAtIsSetAsync(Guid artifactId, DateTimeOffset expected)
    {
        // timestamptz keeps microseconds; the fake clock's sub-microsecond ticks would otherwise differ.
        (await AbsentAtAsync(artifactId)).ShouldNotBeNull().ShouldBe(
            expected.ToUniversalTime(), TimeSpan.FromMicroseconds(1));
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private ILogger<T> Logger<T>() =>
        LoggerFactory.Create(builder => builder.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace)).CreateLogger<T>();

    private static string Timestamp(DateTimeOffset instant) =>
        $"'{instant.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture)}Z'::timestamptz";

    private static string Quote(string? value) =>
        value is null ? "null" : $"'{value}'";
}
