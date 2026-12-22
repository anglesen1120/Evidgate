using System.Globalization;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application.Deletion;
using Evidgate.Modules.Evidence.Application.Retention;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.UsageRollupScheduleTests;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The retention job over its real dependencies: a dedicated real PostgreSQL database, the real SeaweedFS bucket of
/// the class, the app role's scope factory and audit trail, the sweep role's connection to the two owner functions,
/// and the task queue's writer. Nothing stands in for production code; only the storage seam can carry a fault.
/// </summary>
internal sealed partial class EvidenceRetentionWorld : IAsyncDisposable
{
    /// <summary>The task payload's cycle; any value works because the handler keys its work on the clock.</summary>
    internal const string Cycle = "2026-12-23";

    /// <summary>The execution key every seeded artifact carries, in the shape the artifact guard requires.</summary>
    internal const string ExecutionKey = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    internal const string XmlType = "application/xml";

    private readonly PostgresTenancyFixture _fixture;
    private readonly SeaweedFsStore _store;
    private readonly ServiceProvider _provider;
    private readonly NpgsqlDataSource _appDataSource;
    private readonly IObjectStorage _inner;

    private EvidenceRetentionWorld(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        string database,
        ServiceProvider provider,
        NpgsqlDataSource appDataSource,
        IObjectStorage inner)
    {
        _fixture = fixture;
        _store = store;
        Database = database;
        _provider = provider;
        _appDataSource = appDataSource;
        _inner = inner;
    }

    internal string Database { get; }

    internal SeaweedFsStore Store => _store;

    /// <summary>The real object store, for arranging and checking bytes outside any decorator.</summary>
    internal IObjectStorage Storage => _inner;

    internal ServiceProvider Services => _provider;

    internal NpgsqlDataSource AppDataSource => _appDataSource;

    internal PostgresTenancyFixture Fixture => _fixture;

    /// <summary>
    /// Starts a world on a fresh database seeded from the template. <paramref name="values"/> are extra host
    /// configuration entries (<c>EVIDGATE__RETENTION__ENABLED</c> and the like) layered over the object store's.
    /// </summary>
    internal static async Task<EvidenceRetentionWorld> StartAsync(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        params (string Key, string? Value)[] values)
    {
        var dedicated = await fixture.CreateDedicatedDatabaseAsync();
        var database = dedicated.Name;
        var configuration = new Dictionary<string, string?>(store.Configuration(), StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            configuration[key] = value;
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(configuration).Build();
        var appDataSource = NpgsqlDataSource.Create(fixture.AppConnectionString(database));
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(appDataSource);
        services.AddLogging();
        services.AddEvidgateTenancy();
        services.AddEvidgateTasks(WorkerTasks(config, fixture.WorkerConnectionString(database)));
        services.RemoveAll<IWorkerSchedDataSource>();
        services.AddSingleton<IWorkerSchedDataSource>(_ => new SweepRoleDataSource(fixture, database));
        services.AddEvidgateObjectStorage();
        services.AddOptions<RetentionLimits>().BindConfiguration(RetentionLimits.SectionName)
            .ValidateDataAnnotations()
            .Validate(limits => limits.IsCoherent, "the retention limits are coherent")
            .ValidateOnStart();

        var provider = services.BuildServiceProvider();
        try
        {
            var inner = provider.GetRequiredService<IObjectStorage>();
            return new EvidenceRetentionWorld(fixture, store, database, provider, appDataSource, inner);
        }
        catch
        {
            await provider.DisposeAsync();
            await appDataSource.DisposeAsync();
            await dedicated.DisposeAsync();
            throw;
        }
    }

    /// <summary>The task queue's options with the Worker's connection string, as the Worker composes them.</summary>
    private static IConfiguration WorkerTasks(IConfiguration configuration, string workerConnectionString) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(configuration.AsEnumerable())
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [$"{TasksOptions.SectionName}:PollIntervalMilliseconds"] = "50",
                [$"{TasksOptions.SectionName}:BatchSize"] = "50",
                [$"{TasksOptions.SectionName}:VisibilityTimeoutSeconds"] = "300",
                [$"{TasksOptions.SectionName}:ScheduleLookbackSeconds"] = "300",
                [$"{TasksOptions.SectionName}:WorkerConnectionString"] = workerConnectionString,
            })
            .Build();

    /// <summary>The sweep role's data source for this world's database, injected in place of the fixture's default.</summary>
    internal IWorkerSchedDataSource SweepDataSource() => new SweepRoleDataSource(_fixture, Database);

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _appDataSource.DisposeAsync();
        await _fixture.DropDatabaseAsync(Database);
    }

    /// <summary>One new tenant in this world's database with its own organization, project and a completed run.</summary>
    internal async Task<RetentionTenant> SeedTenantAsync(string slug = "acme")
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var organizationSlug = Unique.Slug(slug);
        var projectSlug = Unique.Slug("pp");
        await _fixture.ExecuteAsync(
            Database,
            $"""
            insert into public.organization (id, name, slug) values ('{org:D}', '{slug}', '{organizationSlug}');
            insert into public.project (id, org_id, name, slug) values ('{project:D}', '{org:D}', 'pp', '{projectSlug}');
            """);
        var runId = await RunRowSeeder.SeedRunAsync(_fixture, Database, org);
        await SetRunStateAsync(org, runId, "complete");
        return new RetentionTenant(org, project, runId);
    }

    /// <summary>Walks a seeded run through the transition allow-list to <c>complete</c>.</summary>
    internal async Task SetRunStateAsync(Guid orgId, Guid runId, string state)
    {
        string[] path = state == "complete"
            ? ["queued", "running", "collecting", "complete"]
            : [state];
        foreach (var next in path)
        {
            var updated = await _fixture.ScalarAsync<int>(
                Database,
                $"with changed as (update public.run set state = '{next}' where org_id = '{orgId:D}' and id = '{runId:D}' returning 1) select count(*)::integer from changed");
            updated.ShouldBe(1, $"run {runId:D} moves to {next}");
        }
    }

    /// <summary>
    /// Seeds rows in the bulk shapes the plan-size tests need: mostly rejected rows with a smaller slice of ready
    /// rows and of pending_delete rows, all under one org and project.
    /// </summary>
    internal async Task SeedBulkAsync(
        RetentionTenant tenant, int rejected, int ready, int pendingDelete, int ageDays = 30)
    {
        var org = tenant.Org;
        var project = tenant.Project;
        var run = tenant.RunId;
        var sql = $"""
            insert into public.artifact
              (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key,
               media_type, checksum, sensitivity, scan_state, state, expires_at, created_at)
            select gen.id, '{org:D}', '{project:D}', '{run:D}', '{ExecutionKey}', 1, 'raw_report',
                   'org/{org:D}/project/{project:D}/run/{run:D}/attempt/{ExecutionKey}/1/' || gen.id,
                   '{XmlType}', 'sha256:' || lpad(to_hex(gen.n), 64, '0'),
                   'normal', 'clean', gen.state, gen.expires_at,
                   case when gen.state = 'pending_delete' then now() - interval '2 hours'
                        else now() - interval '{ageDays} days' end
              from (
                select gen_random_uuid() as id, n,
                       case
                         when n <= {rejected} then 'rejected'
                         when n <= {rejected + ready} then 'ready'
                         else 'pending_delete'
                       end as state,
                       case when n > {rejected} and n <= {rejected + ready}
                            then now() - interval '1 day' else null end as expires_at
                  from generate_series(1, {rejected + ready + pendingDelete}) as n) gen
            """;
        var seed = $"""
            with inserted as ({sql} returning 1) select count(*)::integer from inserted
            """;
        (await _fixture.ScalarAsync<int>(Database, seed)).ShouldBe(rejected + ready + pendingDelete);
        await _fixture.ExecuteAsync(Database, "analyze public.artifact");
    }

    /// <summary>The plan of one statement, as the planner wrote it, with sequential scans disabled.</summary>
    internal async Task<IReadOnlyList<string>> ExplainAsync(Guid orgId, string sql)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = await _fixture.OpenSuperuserAsync(Database);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var setup = connection.CreateCommand())
        {
            setup.Transaction = transaction;
            setup.CommandText = "set local enable_seqscan = off;";
            await setup.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var tenant = connection.CreateCommand())
        {
            tenant.Transaction = transaction;
            tenant.CommandText = $"select set_config('evidgate.org_id', '{orgId:D}', true)";
            await tenant.ExecuteNonQueryAsync(cancellationToken);
        }

        var lines = new List<string>();
        await using (var explain = connection.CreateCommand())
        {
            explain.Transaction = transaction;
            explain.CommandText = "explain (format text) " + sql;
            await using var reader = await explain.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                lines.Add(reader.GetString(0));
            }
        }

        await transaction.RollbackAsync(cancellationToken);
        return lines;
    }

    /// <summary>The due count's production SQL with the named parameters bound as literals.</summary>
    internal static string DueSqlFor(Guid orgId, DateTimeOffset now, int defaultDays) =>
        ArtifactSweepSql.CountDue
            .Replace("@org_id", $"'{orgId:D}'::uuid", StringComparison.Ordinal)
            .Replace("@default_days", defaultDays.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("@reprocess_since", $"'{(now - ArtifactSweeps.ReprocessHoldsFor).UtcDateTime:O}'::timestamptz", StringComparison.Ordinal)
            .Replace("@now", $"'{now.UtcDateTime:O}'::timestamptz", StringComparison.Ordinal)
            .Replace("@limit", "500", StringComparison.Ordinal);

    /// <summary>The pending read's production SQL with the named parameters bound as literals.</summary>
    internal static string PendingSqlFor(Guid orgId) =>
        ArtifactSweepSql.ReadPendingDelete
            .Replace("@org_id", $"'{orgId:D}'::uuid", StringComparison.Ordinal)
            .Replace("@after", "'00000000-0000-0000-0000-000000000000'::uuid", StringComparison.Ordinal)
            .Replace("@marked_before", "null", StringComparison.Ordinal)
            .Replace("@limit", "500", StringComparison.Ordinal);

    /// <summary>Rows the superuser reads from one query.</summary>
    internal Task<IReadOnlyList<string>> CatalogLinesAsync(string sql) =>
        _fixture.ColumnAsync<string>(Database, sql);
}

/// <summary>One tenant of a retention world: its organization, its project and its completed run.</summary>
internal sealed record RetentionTenant(Guid Org, Guid Project, Guid RunId);

/// <summary>The fixed retention limits a world runs with; every test uses the documented defaults unless it says so.</summary>
internal sealed class FixedRetentionLimits(RetentionLimits value) : IOptionsMonitor<RetentionLimits>
{
    public RetentionLimits CurrentValue { get; } = value;

    public RetentionLimits Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<RetentionLimits, string?> listener) => null;
}
