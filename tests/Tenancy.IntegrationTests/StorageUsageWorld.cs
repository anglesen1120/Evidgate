using System.Globalization;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.Modules.Evidence.Application.StorageUsage;
using Evidgate.Modules.Usage;
using Evidgate.Modules.Usage.Application;
using Evidgate.Modules.Usage.Contracts;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using NpgsqlTypes;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.UsageRollupScheduleTests;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The daily storage usage roll-up over a dedicated real PostgreSQL database: the production tenancy, task queue,
/// usage ledger and evidence roll-up registrations, a fake clock, and the sweep role's org listing. Nothing stands in
/// for production code except the clock (and the switchable ledger, whose fault is off unless a test arms it).
/// </summary>
internal sealed class StorageUsageWorld : IAsyncDisposable
{
    internal const string DefaultCycle = "2026-03-03";

    internal const string ExecutionKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly PostgresTenancyFixture _fixture;
    private readonly DedicatedDatabase _dedicated;
    private readonly ServiceProvider _provider;
    private readonly NpgsqlDataSource _appDataSource;

    private StorageUsageWorld(
        PostgresTenancyFixture fixture,
        DedicatedDatabase dedicated,
        ServiceProvider provider,
        NpgsqlDataSource appDataSource,
        FakeTimeProvider clock,
        LedgerFault fault)
    {
        _fixture = fixture;
        _dedicated = dedicated;
        Database = dedicated.Name;
        _provider = provider;
        _appDataSource = appDataSource;
        Clock = clock;
        Fault = fault;
    }

    internal string Database { get; }

    internal ServiceProvider Services => _provider;

    internal FakeTimeProvider Clock { get; }

    internal LedgerFault Fault { get; }

    internal PostgresTenancyFixture Fixture => _fixture;

    internal NpgsqlDataSource AppDataSource => _appDataSource;

    internal static async Task<StorageUsageWorld> StartAsync(
        PostgresTenancyFixture fixture,
        DateTimeOffset? now = null)
    {
        var dedicated = await fixture.CreateDedicatedDatabaseAsync().ConfigureAwait(false);
        var database = dedicated.Name;
        var clock = new FakeTimeProvider(now ?? new DateTimeOffset(2026, 3, 3, 2, 0, 0, TimeSpan.Zero));
        var fault = new LedgerFault();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [$"{TasksOptions.SectionName}:PollIntervalMilliseconds"] = "50",
            [$"{TasksOptions.SectionName}:BatchSize"] = "50",
            [$"{TasksOptions.SectionName}:VisibilityTimeoutSeconds"] = "300",
            [$"{TasksOptions.SectionName}:ScheduleLookbackSeconds"] = "300",
            [$"{TasksOptions.SectionName}:WorkerConnectionString"] = fixture.WorkerConnectionString(database),
        }).Build();

        var appDataSource = NpgsqlDataSource.Create(fixture.AppConnectionString(database));
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(appDataSource);
        services.AddSingleton<TimeProvider>(clock);
        services.AddLogging();
        services.TryAddSingleton<IRequestPrincipalAccessor>(new RequestPrincipalAccessor());
        services.AddEvidgateTenancy();
        services.AddEvidgateTasks(config);
        services.AddUsageModule();
        services.RemoveAll<IUsageLedger>();
        services.AddScoped<IUsageLedger>(sp => new SwitchableLedger(
            new UsageContracts(
                sp.GetRequiredService<UsageLedgerStore>(),
                sp.GetRequiredService<LedgerRedateAudit>(),
                sp.GetRequiredService<ITenantScopeAccessor>()),
            fault));
        services.AddEvidenceStorageUsage();
        services.RemoveAll<IWorkerSchedDataSource>();
        services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleDataSource(fixture, database));

        var provider = services.BuildServiceProvider();
        try
        {
            return new StorageUsageWorld(fixture, dedicated, provider, appDataSource, clock, fault);
        }
        catch
        {
            await provider.DisposeAsync().ConfigureAwait(false);
            await appDataSource.DisposeAsync().ConfigureAwait(false);
            await dedicated.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync().ConfigureAwait(false);
        await _appDataSource.DisposeAsync().ConfigureAwait(false);
        await _dedicated.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>One organization with the given number of projects and a completed run for its artifacts.</summary>
    internal async Task<(Guid Org, IReadOnlyList<Guid> Projects, Guid RunId)> SeedOrgAsync(
        string slugStem,
        int projects = 1)
    {
        var org = Guid.CreateVersion7();
        var projectIds = new List<Guid>(projects);
        for (var index = 0; index < projects; index++)
        {
            projectIds.Add(Guid.CreateVersion7());
        }

        await using var connection = await _fixture.OpenSuperuserAsync(Database).ConfigureAwait(false);
        await using (var organization = connection.CreateCommand())
        {
            organization.CommandText = "insert into public.organization (id, name, slug) values (@id, @name, @slug)";
            organization.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = org });
            organization.Parameters.Add(new NpgsqlParameter("name", NpgsqlDbType.Text) { Value = slugStem });
            organization.Parameters.Add(new NpgsqlParameter("slug", NpgsqlDbType.Text) { Value = Unique.Slug(slugStem) });
            await organization.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        foreach (var project in projectIds)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText =
                "insert into public.project (id, org_id, name, slug) values (@id, @org_id, 'pp', @slug)";
            insert.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = project });
            insert.Parameters.Add(new NpgsqlParameter("org_id", NpgsqlDbType.Uuid) { Value = org });
            insert.Parameters.Add(new NpgsqlParameter("slug", NpgsqlDbType.Text) { Value = Unique.Slug("pp") });
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        var runId = await RunRowSeeder.SeedRunAsync(_fixture, Database, org).ConfigureAwait(false);
        return (org, projectIds, runId);
    }

    /// <summary>One artifact row with the exact instants its holding interval needs.</summary>
    internal async Task<Guid> SeedArtifactAsync(
        Guid org,
        Guid project,
        Guid runId,
        string state,
        long? bytes,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
    {
        var id = Guid.CreateVersion7();
        await using var connection = await _fixture.OpenSuperuserAsync(Database).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            insert into public.artifact
                (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, bytes,
                 checksum, sensitivity, scan_state, state, created_at, updated_at)
            values
                (@id, @org_id, @project_id, @run_id, @execution_key, 1, 'raw_report',
                 'org/' || @org_id::text || '/project/' || @project_id::text || '/run/' || @run_id::text
                   || '/attempt/' || @execution_key || '/1/' || @id::text,
                 'application/xml', @bytes, 'sha256:' || repeat('a', 64), 'normal', 'clean', @state,
                 @created_at, @updated_at)
            """;
        command.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = id });
        command.Parameters.Add(new NpgsqlParameter("org_id", NpgsqlDbType.Uuid) { Value = org });
        command.Parameters.Add(new NpgsqlParameter("project_id", NpgsqlDbType.Uuid) { Value = project });
        command.Parameters.Add(new NpgsqlParameter("run_id", NpgsqlDbType.Uuid) { Value = runId });
        command.Parameters.Add(new NpgsqlParameter("execution_key", NpgsqlDbType.Text) { Value = ExecutionKey });
        command.Parameters.Add(new NpgsqlParameter("bytes", NpgsqlDbType.Bigint) { Value = (object?)bytes ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("state", NpgsqlDbType.Text) { Value = state });
        command.Parameters.Add(new NpgsqlParameter("created_at", NpgsqlDbType.TimestampTz) { Value = createdAt });
        command.Parameters.Add(new NpgsqlParameter("updated_at", NpgsqlDbType.TimestampTz) { Value = updatedAt });
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        return id;
    }

    /// <summary>Seeds many ready artifacts of one size and creation instant, for the statement-budget case.</summary>
    internal async Task SeedReadyBulkAsync(Guid org, Guid project, Guid runId, int count, int bytes, string created)
    {
        await _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.artifact
                (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, media_type, bytes,
                 checksum, sensitivity, scan_state, state, created_at, updated_at)
            select gen.id, '{org:D}', '{project:D}', '{runId:D}', '{ExecutionKey}', 1, 'raw_report',
                   'org/{org:D}/project/{project:D}/run/{runId:D}/attempt/{ExecutionKey}/1/' || gen.id,
                   'application/xml', {bytes}, 'sha256:' || repeat('a', 64), 'normal', 'clean', 'ready',
                   timestamptz '{created}', timestamptz '{created}'
              from (select gen_random_uuid() as id from generate_series(1, {count})) gen
            """).ConfigureAwait(false);
        await _fixture.ExecuteAsync(Database, "analyze public.artifact").ConfigureAwait(false);
    }

    /// <summary>The scan task of one cycle, as the schedule's payload would fire it.</summary>
    internal Task InvokeScanAsync(string cycle = DefaultCycle) =>
        InvokeAsync(StorageUsageSweeps.ScanTaskType, new { cycle }, orgId: null);

    internal Task InvokeOrgAsync(Guid orgId, string cycle = DefaultCycle) =>
        InvokeAsync(StorageUsageSweeps.OrgTaskType, new { cycle }, orgId);

    internal Task InvokeProjectAsync(Guid orgId, Guid projectId, string cycle = DefaultCycle) =>
        InvokeAsync(StorageUsageSweeps.ProjectTaskType, new { cycle, project_id = projectId }, orgId);

    /// <summary>Runs the whole chain the way the Worker would: scan, then every org task, then every project task.</summary>
    internal async Task DispatchAllAsync(string cycle = DefaultCycle)
    {
        await InvokeScanAsync(cycle).ConfigureAwait(false);

        var orgs = await QueryAsync(
            $"select distinct org_id::text from public.task where task_type = '{StorageUsageSweeps.OrgTaskType}' order by 1",
            reader => Guid.Parse(reader.GetString(0), CultureInfo.InvariantCulture)).ConfigureAwait(false);
        foreach (var orgId in orgs)
        {
            await InvokeOrgAsync(orgId, cycle).ConfigureAwait(false);
        }

        var projects = await QueryAsync(
            $"""
             select org_id::text, payload::text
               from public.task
              where task_type = '{StorageUsageSweeps.ProjectTaskType}'
              order by idempotency_key
             """,
            reader => (Org: Guid.Parse(reader.GetString(0), CultureInfo.InvariantCulture), Payload: reader.GetString(1)))
            .ConfigureAwait(false);
        foreach (var project in projects)
        {
            await InvokePayloadAsync(StorageUsageSweeps.ProjectTaskType, project.Org, project.Payload).ConfigureAwait(false);
        }
    }

    /// <summary>The task rows of one type: their idempotency key, tenant and payload text.</summary>
    internal Task<IReadOnlyList<(string Key, Guid? Org, string Payload)>> TasksAsync(string taskType) =>
        QueryAsync(
            $"""
             select idempotency_key, org_id::text, payload::text
               from public.task
              where task_type = '{taskType}'
              order by idempotency_key
             """,
            reader => (
                Key: reader.GetString(0),
                Org: reader.IsDBNull(1) ? (Guid?)null : Guid.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                Payload: reader.GetString(2)));

    internal async Task InvokeAsync(string taskType, object payload, Guid? orgId)
    {
        var json = JsonSerializer.Serialize(payload);
        if (orgId is { } org)
        {
            await InvokePayloadAsync(taskType, org, json).ConfigureAwait(false);
        }
        else
        {
            var invoker = Invoker(taskType);
            invoker.RequiresTenant.ShouldBeFalse();
            await invoker.InvokeAsync(json, null, TestContext.Current.CancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task InvokePayloadAsync(string taskType, Guid orgId, string payloadJson)
    {
        var invoker = Invoker(taskType);
        invoker.RequiresTenant.ShouldBeTrue();
        await invoker.InvokeWithoutScopeAsync(payloadJson, orgId, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    internal ITaskHandlerInvoker Invoker(string taskType)
    {
        var registry = _provider.GetRequiredService<ITaskHandlerRegistry>();
        registry.TryGet(taskType, out var invoker).ShouldBeTrue($"the handler for {taskType} is composed");
        return invoker!;
    }

    /// <summary>The stored daily rows of one org/project, oldest day first.</summary>
    internal async Task<IReadOnlyList<DailyRow>> DailyRowsAsync(Guid org, Guid project) =>
        await QueryAsync(
            $"""
             select day::text, bytes_stored::text, objects::text, byte_seconds::text, gb_month::text,
                    coalesce(egress_bytes::text, 'null'), coalesce(egress_unavailable_reason, 'null'),
                    artifact_failures::text
               from public.storage_usage_daily
              where org_id = '{org:D}' and project_id = '{project:D}'
              order by day
             """,
            reader => new DailyRow(
                DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                long.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                int.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                decimal.Parse(reader.GetString(4), CultureInfo.InvariantCulture),
                reader.GetString(5) == "null" ? null : long.Parse(reader.GetString(5), CultureInfo.InvariantCulture),
                reader.GetString(6) == "null" ? null : reader.GetString(6),
                int.Parse(reader.GetString(7), CultureInfo.InvariantCulture))).ConfigureAwait(false);

    /// <summary>The org's ledger rows, billing-key order.</summary>
    internal async Task<IReadOnlyList<LedgerRow>> LedgerRowsAsync(Guid org, Guid? project = null)
    {
        var projectFilter = project is { } scoped ? $" and project_id = '{scoped:D}'" : string.Empty;
        return await QueryAsync(
            $"""
             select billing_key, coalesce(project_id::text, 'null'), metric, quantity::text, unit, period,
                    coalesce(original_period, ''),
                    to_char(occurred_at at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS"Z"')
               from public.usage_ledger_entry
              where org_id = '{org:D}'{projectFilter}
              order by billing_key
             """,
            reader => new LedgerRow(
                reader.GetString(0),
                reader.GetString(1) == "null" ? null : Guid.Parse(reader.GetString(1), CultureInfo.InvariantCulture),
                reader.GetString(2),
                decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                DateTimeOffset.ParseExact(
                    reader.GetString(7),
                    "yyyy-MM-dd'T'HH:mm:ss'Z'",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal))).ConfigureAwait(false);
    }

    internal Task<long> RowCountAsync(string sql) =>
        _fixture.ScalarAsync<long>(Database, sql);

    internal async Task ExecuteAsync(string sql)
    {
        await _fixture.ExecuteAsync(Database, sql).ConfigureAwait(false);
    }

    internal async Task<int> ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(Database).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    /// <summary>Issues a billing statement for the org's period, the same owner row the usage suite writes.</summary>
    internal Task IssueStatementAsync(Guid org, string period) =>
        ExecuteAsync(
            """
            insert into public.billing_statement
                (id, org_id, period, kind, total_amount, currency, line_count, content_hash, worksheet_json,
                 issued_by, issued_at)
            values (@id, @org_id, @period, 'invoice', 1, 'USD', 1, @content_hash, '{}'::jsonb, @issued_by, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("org_id", org),
            ("period", period),
            ("content_hash", new string('a', 64)),
            ("issued_by", Guid.CreateVersion7()));

    /// <summary>The org's re-dated ledger moves as <c>original_period|period|count</c> in chain order.</summary>
    internal async Task<IReadOnlyList<string>> RedateAuditAsync(Guid org) =>
        await _fixture.ColumnAsync<string>(
            Database,
            $"""
             select coalesce(metadata ->> 'original_period', '-') || '|' || coalesce(metadata ->> 'period', '-')
                    || '|' || coalesce(metadata ->> 'count', '-')
               from public.audit_log
              where org_id = '{org:D}' and action = 'usage.entry_redated'
              order by seq
             """).ConfigureAwait(false);

    /// <summary>The plan of one statement as superuser with sequential scans disabled, the retention world's helper.</summary>
    internal async Task<IReadOnlyList<string>> ExplainAsync(Guid org, string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await _fixture.OpenSuperuserAsync(Database).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using (var setup = connection.CreateCommand())
        {
            setup.Transaction = transaction;
            setup.CommandText = "set local enable_seqscan = off;";
            await setup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using (var tenant = connection.CreateCommand())
        {
            tenant.Transaction = transaction;
            tenant.CommandText = $"select set_config('evidgate.org_id', '{org:D}', true)";
            await tenant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        var lines = new List<string>();
        await using (var explain = connection.CreateCommand())
        {
            explain.Transaction = transaction;
            explain.CommandText = "explain (format text) " + sql;
            await using var reader = await explain.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                lines.Add(reader.GetString(0));
            }
        }

        await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        return lines;
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(Database).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(false))
        {
            rows.Add(map(reader));
        }

        return rows;
    }
}

/// <summary>One stored daily row.</summary>
internal sealed record DailyRow(
    DateOnly Day,
    long BytesStored,
    int Objects,
    decimal ByteSeconds,
    decimal GbMonth,
    long? EgressBytes,
    string? EgressReason,
    int Failures);

/// <summary>One stored ledger row.</summary>
internal sealed record LedgerRow(
    string BillingKey,
    Guid? ProjectId,
    string Metric,
    decimal Quantity,
    string Unit,
    string Period,
    string OriginalPeriod,
    DateTimeOffset OccurredAt);

/// <summary>The fault a test may arm on the ledger wrapper; the initial arming is the next RecordAsync throw.</summary>
internal sealed class LedgerFault
{
    public Exception? FailNext { get; set; }

    public int Calls;
}

/// <summary>The real ledger, except that a test may arm one failing RecordAsync call.</summary>
internal sealed class SwitchableLedger(UsageContracts inner, LedgerFault fault) : IUsageLedger
{
    public Task<UsageBatchResult> RecordAsync(RecordUsageBatchRequest request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref fault.Calls);
        if (fault.FailNext is { } error)
        {
            fault.FailNext = null;
            return Task.FromException<UsageBatchResult>(error);
        }

        return inner.RecordAsync(request, cancellationToken);
    }

    public Task<UsageEntryRecord?> FindAsync(string billingKey, CancellationToken cancellationToken) =>
        inner.FindAsync(billingKey, cancellationToken);
}
