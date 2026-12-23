using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Application.Retention;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>One <c>artifact</c> row a test seeds, with the columns the retention job depends on.</summary>
internal sealed record ArtifactSeed
{
    /// <summary>The lifecycle state; <c>ready</c> unless a test seeds a row it wants left or finished.</summary>
    public string State { get; init; } = "ready";

    /// <summary>The row's <c>created_at</c>; the sandbox clock's instant unless a test pins a boundary.</summary>
    public DateTimeOffset? CreatedAt { get; init; }

    /// <summary>The row's <c>expires_at</c>, when a test needs an explicit deadline.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    public string? FailureCode { get; init; }

    /// <summary>Whether the bytes are really put in the class bucket at the row's own key.</summary>
    public bool StoreObject { get; init; } = true;

    public Guid? AttemptId { get; init; }

    /// <summary>True to skip the attempt foreign key (a frozen row needs no <c>case_attempt</c> to exist).</summary>
    public bool SkipForeignKeys { get; init; }

    public string Kind { get; init; } = "raw_report";

    public string MediaType { get; init; } = EvidenceRetentionWorld.XmlType;

    public string ScanState { get; init; } = "clean";

    public string Sensitivity { get; init; } = "normal";

    public string? Checksum { get; init; }

    public byte[] Body { get; init; } = "<report/>"u8.ToArray();

    /// <summary>The run the row names, or null for the tenant's own completed run.</summary>
    public Guid? RunId { get; init; }

    /// <summary>
    /// True to seed a run-less input artifact (kind must be <c>requirement_document</c> or
    /// <c>requirement_image</c>): no run columns, and the object key under <c>input/</c>.
    /// </summary>
    public bool Input { get; init; }
}

/// <summary>A seeded artifact: its id and the object key its row names.</summary>
internal sealed record SeededArtifact(Guid Id, string ObjectKey);

/// <summary>What one <see cref="EvidenceRetentionWorld.RunRetentionAsync"/> run is given.</summary>
internal sealed record RetentionRun
{
    public IObjectStorage? Storage { get; init; }

    public TimeProvider? Clock { get; init; }

    public RetentionJobOptions Options { get; init; } = new() { Enabled = true, DryRun = false };

    public RetentionLimits Limits { get; init; } = new();

    public int Part { get; init; }

    public Guid? After { get; init; }

    public bool Tried { get; init; }

    public bool Confirmed { get; init; }

    public bool PassEnded { get; init; }
}

internal sealed partial class EvidenceRetentionWorld
{
    /// <summary>Seeds one artifact row as the migration owner, writing its bytes first when asked to.</summary>
    internal async Task<SeededArtifact> SeedArtifactAsync(
        RetentionTenant tenant,
        ArtifactSeed seed,
        DateTimeOffset createdAt)
    {
        var id = Guid.CreateVersion7();
        var runId = seed.RunId ?? tenant.RunId;
        var key = seed.Input
            ? $"org/{tenant.Org:D}/project/{tenant.Project:D}/input/{id:D}"
            : $"org/{tenant.Org:D}/project/{tenant.Project:D}/run/{runId:D}"
                + $"/attempt/{ExecutionKey}/1/{id:D}";
        var runColumns = seed.Input
            ? "null, null, null"
            : $"'{runId:D}', '{ExecutionKey}', 1";
        var attempt = seed.Input
            ? "null"
            : seed.AttemptId is { } attemptId ? $"'{attemptId:D}'" : "null";
        var createdAtUtc = (seed.CreatedAt ?? createdAt).ToUniversalTime();
        var expires = seed.ExpiresAt?.ToUniversalTime();
        var checksum = seed.Checksum ?? "sha256:"
            + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id.ToString("D"))));

        if (seed.StoreObject)
        {
            await _store.PutAsync(key, seed.Body);
        }

        var sql = $"""
            insert into public.artifact
              (id, org_id, project_id, run_id, execution_key, attempt_no, attempt_id, kind, object_key,
               media_type, checksum, sensitivity, scan_state, state, expires_at, failure_code, bytes, created_at)
            values ('{id:D}', '{tenant.Org:D}', '{tenant.Project:D}', {runColumns},
                   {attempt}, '{seed.Kind}', '{key}',
                   '{seed.MediaType}', '{checksum}', '{seed.Sensitivity}', '{seed.ScanState}', '{seed.State}',
                   {(expires is { } at ? $"'{at:O}'" : "null")},
                   {(seed.FailureCode is { } code ? $"'{code}'" : "null")},
                   {seed.Body.LongLength.ToString(CultureInfo.InvariantCulture)}, '{createdAtUtc:O}')
            """;

        if (seed.AttemptId is not null && seed.SkipForeignKeys)
        {
            await using var connection = await _fixture.OpenSuperuserAsync(Database);
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, transaction, "set local session_replication_role = replica");
            await ExecuteAsync(connection, transaction, sql);
            await transaction.CommitAsync();
        }
        else
        {
            await _fixture.ExecuteAsync(Database, sql);
        }

        return new SeededArtifact(id, key);
    }

    /// <summary>Seeds one <c>run</c> in the tenant's project by copying the tenant's run row under a new id.</summary>
    internal async Task<Guid> SeedRunAsync(RetentionTenant tenant, string state)
    {
        var runId = Guid.CreateVersion7();
        var source = tenant.RunId;
        await _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.run
              (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
               collection_deadline_at, late_window_minutes, state)
            select '{runId:D}', org_id, project_id, manifest_id, suite_revision_id, environment_revision_id,
                   collection_deadline_at, late_window_minutes, '{state}'
              from public.run
             where org_id = '{tenant.Org:D}' and id = '{source:D}'
            """);
        return runId;
    }

    /// <summary>Adds one <c>retention_policy</c> row for the tenant's project.</summary>
    internal Task SetPolicyAsync(RetentionTenant tenant, int artifactDays, int metadataDays) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.retention_policy (id, org_id, project_id, artifact_days, metadata_days)
            values ('{Guid.CreateVersion7():D}', '{tenant.Org:D}', '{tenant.Project:D}',
                    {artifactDays.ToString(CultureInfo.InvariantCulture)},
                    {metadataDays.ToString(CultureInfo.InvariantCulture)})
            on conflict (org_id, project_id) do update
               set artifact_days = excluded.artifact_days, metadata_days = excluded.metadata_days
            """);

    /// <summary>
    /// One task row naming <paramref name="artifactId"/> in <paramref name="state"/>; the retention due read treats
    /// every state but <c>done</c> as still open work.
    /// </summary>
    internal Task SeedTaskAsync(RetentionTenant tenant, Guid artifactId, string taskType, string state) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.task (id, org_id, queue, task_type, payload, idempotency_key, state)
            values ('{Guid.CreateVersion7():D}', '{tenant.Org:D}', 'default', '{taskType}',
                    jsonb_build_object('artifact_id', '{artifactId:D}'), 'test:{Guid.CreateVersion7():D}', '{state}')
            """);

    /// <summary>One undispatched outbox row naming <paramref name="artifactId"/>.</summary>
    internal Task SeedOutboxAsync(RetentionTenant tenant, Guid artifactId, string taskType) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.outbox
              (id, org_id, aggregate_type, aggregate_id, task_type, payload, idempotency_key)
            values ('{Guid.CreateVersion7():D}', '{tenant.Org:D}', 'artifact', '{artifactId:D}', '{taskType}',
                    jsonb_build_object('artifact_id', '{artifactId:D}'), 'test:{Guid.CreateVersion7():D}')
            """);

    /// <summary>One <c>raw_report</c> row naming <paramref name="artifactId"/>, so the metadata purge keeps it.</summary>
    internal async Task<Guid> SeedRawReportAsync(RetentionTenant tenant, Guid artifactId)
    {
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.raw_report
              (id, org_id, run_id, artifact_id, producer_kind, parser_id, parser_version, outcome,
               declared_tests, declared_failures, declared_errors, declared_skipped,
               observed_tests, observed_failures, observed_errors, observed_skipped, discrepancies)
            values ('{id:D}', '{tenant.Org:D}', '{tenant.RunId:D}', '{artifactId:D}',
                    'pytest-junitxml', 'junit-pytest', '1.0.0', 'mapped',
                    1, 0, 0, 0, 1, 0, 0, 0, '[]'::jsonb)
            """);
        return id;
    }

    /// <summary>One <c>raw_report_reprocess</c> request naming <paramref name="artifactId"/>, so the purge keeps it.</summary>
    internal Task SeedReprocessAsync(
        RetentionTenant tenant, Guid artifactId, Guid sourceRawReportId, DateTimeOffset? createdAt = null) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.raw_report_reprocess
              (id, org_id, run_id, artifact_id, source_raw_report_id, parser_id, parser_version, created_at)
            values ('{Guid.CreateVersion7():D}', '{tenant.Org:D}', '{tenant.RunId:D}', '{artifactId:D}',
                    '{sourceRawReportId:D}', 'junit-pytest', '1.0.0',
                    '{(createdAt ?? DateTimeOffset.UtcNow).UtcDateTime:O}')
            """);

    /// <summary>One <c>authoring_intake</c> row naming <paramref name="artifactId"/>, so the purge keeps it.</summary>
    internal async Task<Guid> SeedIntakeAsync(RetentionTenant tenant, Guid artifactId, string state = "received")
    {
        var intake = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.authoring_intake
              (id, org_id, project_id, feature_node_id, kind, artifact_id, media_type, declared_bytes, caps)
            values ('{intake:D}', '{tenant.Org:D}', '{tenant.Project:D}', null, 'image',
                    '{artifactId:D}', 'image/png', 128, jsonb_build_object())
            """);
        if (state != "received")
        {
            await _fixture.ExecuteAsync(
                Database,
                $"update public.authoring_intake set state = '{state}' where id = '{intake:D}'");
        }

        return intake;
    }

    /// <summary>One stored <c>authoring_generation</c> naming <paramref name="intakeId"/>.</summary>
    internal Task SeedGenerationAsync(RetentionTenant tenant, Guid intakeId)
    {
        var generation = Guid.CreateVersion7();
        var hash = "sha256:" + new string('c', 64);
        return _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.authoring_generation
              (id, org_id, project_id, action, intake_ids, input_refs, ai_settings_ref, role_profile_ref,
               output_kind, output_schema_version, prompt_version, model_tier, model,
               input_hash, cache_key, idempotency_key, request_hash)
            values ('{generation:D}', '{tenant.Org:D}', '{tenant.Project:D}', 'checklist',
                    jsonb_build_array('{intakeId:D}'::uuid), jsonb_build_object(), jsonb_build_object(),
                    jsonb_build_object(),
                    'checklist', 'v1', 'v1', 'small', 'test-model',
                    '{hash}', '{hash}', 'test:{generation:D}', '{hash}')
            """);
    }

    /// <summary>An intake whose extraction finished and that a stored generation names, so retention never expires it.</summary>
    internal async Task<Guid> SeedUsedIntakeAsync(RetentionTenant tenant, Guid artifactId)
    {
        var intake = await SeedIntakeAsync(tenant, artifactId, "ready");
        await SeedGenerationAsync(tenant, intake);
        return intake;
    }

    /// <summary>One <c>masking_event</c> child of <paramref name="artifactId"/>.</summary>
    internal Task SeedMaskingEventAsync(RetentionTenant tenant, Guid artifactId) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.masking_event (id, org_id, artifact_id, pattern_class, hit_count, action)
            values ('{Guid.CreateVersion7():D}', '{tenant.Org:D}', '{artifactId:D}', 'aws_access_key', 1, 'flagged')
            """);

    /// <summary>Runs the production retention handler for one tenant at <paramref name="now"/>.</summary>
    internal async Task RunRetentionAsync(
        RetentionTenant tenant,
        DateTimeOffset now,
        RetentionRun? settings = null,
        CancellationToken? cancellationToken = null)
    {
        var token = cancellationToken ?? TestContext.Current.CancellationToken;
        settings ??= new RetentionRun();
        var scopes = _provider.GetRequiredService<ITenantScopeFactory>();
        var db = _provider.GetRequiredService<ITenantDb>();
        var audit = _provider.GetRequiredService<IAuditTrail>();
        var tasks = _provider.GetRequiredService<ITaskQueueWriter>();
        var clock = settings.Clock ?? new FakeTimeProvider(now.ToUniversalTime());
        var storage = settings.Storage ?? _inner;
        var deletion = new ArtifactDeletion(
            scopes, db, audit, storage, clock, NullLogger<ArtifactDeletion>.Instance);
        var canary = new ArtifactStoreCanary(scopes, db, storage, NullLogger<ArtifactStoreCanary>.Instance);
        var store = new ArtifactSweepStore(SweepDataSource());
        var handler = new ArtifactRetentionTaskHandler(
            scopes,
            db,
            deletion,
            store,
            canary,
            tasks,
            Options.Create(settings.Options),
            new FixedRetentionLimits(settings.Limits),
            clock,
            NullLogger<ArtifactRetentionTaskHandler>.Instance);

        await handler.HandleAsync(
            new ArtifactRetentionPayload(Cycle, settings.Part, settings.After, settings.Tried, settings.Confirmed, settings.PassEnded),
            tenant.Org,
            token);
    }

    /// <summary>Runs the retention handler for every tenant in the world, at one instant.</summary>
    internal async Task RunRetentionAllAsync(
        IReadOnlyList<RetentionTenant> tenants,
        DateTimeOffset now,
        RetentionRun? settings = null)
    {
        foreach (var tenant in tenants)
        {
            await RunRetentionAsync(tenant, now, settings);
        }
    }

    /// <summary>Calls the metadata purge owner function directly on the sweep role's connection.</summary>
    internal Task<MetadataPurge> PurgeMetadataAsync(
        Guid orgId, int defaultDays, DateTimeOffset asOf, int limit, bool dryRun) =>
        new ArtifactSweepStore(SweepDataSource()).PurgeMetadataAsync(
            orgId, defaultDays, asOf, limit, dryRun, TestContext.Current.CancellationToken);

    /// <summary>The artifact row's <c>state</c>.</summary>
    internal Task<string> StateAsync(RetentionTenant tenant, Guid artifactId) =>
        _fixture.ScalarAsync<string>(
            Database,
            $"select state from public.artifact where org_id = '{tenant.Org:D}' and id = '{artifactId:D}'");

    /// <summary>The artifact row's <c>failure_code</c>.</summary>
    internal Task<string?> FailureCodeAsync(RetentionTenant tenant, Guid artifactId) =>
        _fixture.ScalarAsync<string?>(
            Database,
            $"select failure_code from public.artifact where org_id = '{tenant.Org:D}' and id = '{artifactId:D}'");

    /// <summary>Whether the artifact row still exists at all.</summary>
    internal Task<bool> RowExistsAsync(RetentionTenant tenant, Guid artifactId) =>
        _fixture.ScalarAsync<bool>(
            Database,
            $"select exists (select 1 from public.artifact where org_id = '{tenant.Org:D}' and id = '{artifactId:D}')");

    /// <summary>How many audit rows of one action the org has, optionally for one object.</summary>
    internal Task<long> AuditCountAsync(RetentionTenant tenant, string action, Guid? artifactId = null) =>
        _fixture.ScalarAsync<long>(
            Database,
            $"select count(*) from public.audit_log where org_id = '{tenant.Org:D}' and action = '{action}'"
            + (artifactId is { } id ? $" and object_type = 'artifact' and object_id = '{id:D}'" : string.Empty));

    /// <summary>Every audit row of one action as <c>actor_type|actor_id|object_type|object_id</c>, ordered.</summary>
    internal Task<IReadOnlyList<string>> AuditRowsAsync(RetentionTenant tenant, string action) =>
        _fixture.ColumnAsync<string>(
            Database,
            "select coalesce(actor_type, '-') || '|' || coalesce(actor_id, '-') || '|' || "
            + "coalesce(object_type, '-') || '|' || coalesce(object_id, '-') from public.audit_log "
            + $"where org_id = '{tenant.Org:D}' and action = '{action}' order by seq");

    /// <summary>Whether the real bucket still holds the object at <paramref name="objectKey"/>.</summary>
    internal Task<bool> ObjectExistsAsync(string objectKey) => _store.ExistsAsync(objectKey);

    /// <summary>How many masking-event children one artifact still has.</summary>
    internal Task<long> MaskingEventCountAsync(Guid artifactId) =>
        _fixture.ScalarAsync<long>(
            Database,
            $"select count(*) from public.masking_event where artifact_id = '{artifactId:D}'");

    /// <summary>One tenant's evidence rows that a retention run must never change, as a sorted snapshot.</summary>
    internal async Task<IReadOnlyList<string>> EvidenceSnapshotAsync(RetentionTenant tenant)
    {
        var lines = new List<string>();
        foreach (var table in new[]
                 {
                     "run", "run_state_event", "evidence_revision", "evaluation", "release_decision", "case_attempt",
                 })
        {
            var exists = await _fixture.ScalarAsync<bool>(
                Database,
                $"select to_regclass('public.{table}') is not null");
            if (!exists)
            {
                continue;
            }

            var hasOrg = await _fixture.ScalarAsync<bool>(
                Database,
                $"select exists (select 1 from information_schema.columns where table_schema = 'public' "
                + $"and table_name = '{table}' and column_name = 'org_id')");
            if (!hasOrg)
            {
                continue;
            }

            var rows = await _fixture.ColumnAsync<string>(
                Database,
                $"select row_to_json(t)::text from public.{table} t where org_id = '{tenant.Org:D}' order by 1");
            lines.AddRange(rows.Select(row => table + "|" + row));
        }

        return lines;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}
