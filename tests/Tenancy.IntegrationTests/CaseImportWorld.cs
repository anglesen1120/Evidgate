using System.Net;
using System.Net.Http.Headers;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Parsing;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Junit;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Ingestion.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One stored imported identity as the owner connection reads it.</summary>
internal sealed record CaseImportIdentityRow(
    Guid Id,
    string ProducerId,
    string SuiteKey,
    string Name,
    string State,
    Guid? CaseId,
    Guid? ProposedCaseId,
    int Version,
    DateTimeOffset? ResolvedAt);

/// <summary>
/// One tenant with a project, a run and the two hosts the imported-identity suites need: the real resolver host the
/// routes and the catalog service run on, and (when a store is given) a host the raw-report handler ingests through.
/// </summary>
internal sealed class CaseImportWorld : IAsyncDisposable
{
    internal const string Producer = "pytest-junitxml";

    private const string Commit = "abcdef0123456";

    private readonly TenancyApiFactory _api;
    private readonly TenancyApiFactory? _ingest;
    private readonly SeaweedFsStore? _store;

    private CaseImportWorld(
        PostgresTenancyFixture fixture,
        string database,
        TenancyApiFactory api,
        TenancyApiFactory? ingest,
        SeaweedFsStore? store,
        Guid user,
        Guid org,
        Guid project,
        Guid run)
    {
        Fixture = fixture;
        Database = database;
        _api = api;
        _ingest = ingest;
        _store = store;
        User = user;
        Org = org;
        Project = project;
        RunId = run;
        Client = api.CreateClient();
    }

    internal PostgresTenancyFixture Fixture { get; }

    internal string Database { get; }

    internal HttpClient Client { get; }

    internal Guid User { get; }

    internal Guid Org { get; }

    internal Guid Project { get; }

    internal Guid RunId { get; }

    internal IServiceProvider Services => _api.Services;

    internal Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

    internal string Path => $"/v1/projects/{Project}/case-import-mappings";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<CaseImportWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool hosts,
        SeaweedFsStore? store = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolver(database);
        var user = Guid.CreateVersion7();
        Guid org;
        Guid project;
        using (var setup = api.CreateClient())
        {
            org = await CreateOrgAsync(setup, user, Unique.Slug("imp"));
            project = await CreateProjectAsync(setup, user, org, Unique.Slug("checkout"));
        }

        var run = await RunRowSeeder.SeedRunAsync(fixture, database, org);
        TenancyApiFactory? ingest = null;
        if (store is not null)
        {
            var principal = RequestPrincipal.Service(projectScope: null, [Permissions.Artifact.Write], credentialId: IngestTestWorld.OwnerId);
            ingest = hosts.WithPrincipalConfigured(database, org, project, principal, store.Configuration());
            await fixture.ExecuteAsync(database, $"update public.run set state = 'queued' where id = '{run:D}'");
        }

        return new CaseImportWorld(fixture, database, api, ingest, store, user, org, project, run);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        if (_ingest is not null)
        {
            await _ingest.DisposeAsync();
        }

        await _api.DisposeAsync();
    }

    // ---------------------------------------------------------------- callers and routes

    internal async Task<Action<HttpRequestHeaders>> MemberAsync(string? role)
    {
        var member = await AddMemberAsync(Fixture, Database, Org, role);
        return TenancyApiFactory.Resolved(user: member, orgHeader: Org);
    }

    internal Task<ApiAnswer> ListAsync(Action<HttpRequestHeaders>? caller = null, string? query = null, Guid? project = null) =>
        Client.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{project ?? Project}/case-import-mappings" + (query is null ? string.Empty : "?" + query),
            caller ?? Admin);

    internal Task<ApiAnswer> CreateAsync(
        string suite,
        string name,
        Guid caseId,
        Action<HttpRequestHeaders>? caller = null,
        string? key = null) =>
        Client.SendAsync(
            HttpMethod.Post,
            Path,
            caller ?? Admin,
            new { producer_id = Producer, suite_key = suite, name, case_id = caseId },
            key ?? NewKey());

    internal Task<ApiAnswer> ResolveAsync(Guid mapping, Guid caseId, Action<HttpRequestHeaders>? caller = null, string? key = null) =>
        Client.SendAsync(
            HttpMethod.Post,
            $"/v1/case-import-mappings/{mapping}/resolve",
            caller ?? Admin,
            new { case_id = caseId },
            key ?? NewKey());

    internal Task<ApiAnswer> DismissAsync(Guid mapping, Action<HttpRequestHeaders>? caller = null, string? key = null) =>
        Client.SendAsync(
            HttpMethod.Post,
            $"/v1/case-import-mappings/{mapping}/resolve",
            caller ?? Admin,
            new { action = "dismiss" },
            key ?? NewKey());

    // ---------------------------------------------------------------- catalog cases

    /// <summary>
    /// Registers one case per (path, name) through the catalog service in one commit and returns the ids in order. The
    /// name comes from a sidecar next to each file, so a test chooses what an imported identity can match.
    /// </summary>
    internal Task<Guid[]> RegisterCasesAsync(params (string Path, string Name)[] cases) =>
        RegisterCasesInAsync(Org, Project, cases);

    /// <summary>Registers cases in another tenant or project of the same host (for foreign-project and foreign-org cases).</summary>
    internal async Task<Guid[]> RegisterCasesInAsync(Guid org, Guid project, params (string Path, string Name)[] cases)
    {
        var annotations = cases.Select(_ => Guid.CreateVersion7()).ToArray();
        var files = new List<SourceFile>();
        foreach (var group in cases.Select((item, index) => (item, index)).GroupBy(entry => DirectoryOf(entry.item.Path)))
        {
            var yaml = new StringBuilder("version: 1\ncases:\n");
            foreach (var (item, index) in group)
            {
                yaml.Append("  - file: ").Append(item.Path[(group.Key.Length == 0 ? 0 : group.Key.Length + 1)..]).Append('\n')
                    .Append("    evidgate.id: ").Append(annotations[index]).Append('\n')
                    .Append("    name: ").Append(item.Name).Append('\n');
                files.Add(new SourceFile(item.Path, "test('x')", "playwright", "typescript"));
            }

            files.Add(new SourceFile(group.Key.Length == 0 ? "evidgate.cases.yaml" : group.Key + "/evidgate.cases.yaml", yaml.ToString()));
        }

        await using var services = _api.Services.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(org, null, false, Token);
        var outcome = await services.ServiceProvider.GetRequiredService<ICaseIdentityService>()
            .RegisterDiscoveredAsync(project, Commit, files, Token);
        outcome.Succeeded.ShouldBeTrue(outcome.Failure);
        await scope.CommitAsync(Token);

        // The declared id is the case's annotation id; the case row has its own.
        var ids = new Guid[annotations.Length];
        for (var index = 0; index < annotations.Length; index++)
        {
            ids[index] = await Fixture.ScalarAsync<Guid>(Database, $"select id from public.test_case where annotation_id = '{annotations[index]:D}'");
        }

        return ids;
    }

    private static string DirectoryOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty;

    // ---------------------------------------------------------------- imported identities

    /// <summary>Records identities straight through the registry in its own tenant transaction; returns the not-recorded count.</summary>
    internal Task<int> RecordAsync(params ObservedCaseIdentity[] identities) => RecordAsync(Producer, identities);

    /// <summary>Records identities for one producer straight through the registry in its own tenant transaction.</summary>
    internal async Task<int> RecordAsync(string producer, params ObservedCaseIdentity[] identities)
    {
        await using var services = _api.Services.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeFactory>();
        await using var scope = await scopes.BeginAsync(Org, null, false, Token);
        var dropped = await services.ServiceProvider.GetRequiredService<ICaseImportRegistry>()
            .RecordObservedAsync(Project, RunId, producer, identities, Token);
        await scope.CommitAsync(Token);

        return dropped;
    }

    internal async Task<IReadOnlyList<CaseImportIdentityRow>> RowsAsync(Guid? project = null)
    {
        var json = await Fixture.ScalarAsync<string>(
            Database,
            "select coalesce(jsonb_agg(jsonb_build_object('id', id, 'producer', producer_id, 'suite', suite_key, "
            + "'name', display_name, 'state', state, 'case', case_id, 'proposed', proposed_case_id, 'version', version, "
            + "'resolved', resolved_at) order by created_at, id), '[]'::jsonb)::text "
            + $"from public.case_import_identity where org_id = '{Org:D}' and project_id = '{project ?? Project:D}'");
        using var document = JsonDocument.Parse(json);

        return [.. document.RootElement.EnumerateArray().Select(row => new CaseImportIdentityRow(
            row.GetProperty("id").GetGuid(),
            row.GetProperty("producer").GetString()!,
            row.GetProperty("suite").GetString()!,
            row.GetProperty("name").GetString()!,
            row.GetProperty("state").GetString()!,
            Nullable(row, "case"),
            Nullable(row, "proposed"),
            row.GetProperty("version").GetInt32(),
            row.GetProperty("resolved").ValueKind == JsonValueKind.Null ? null : row.GetProperty("resolved").GetDateTimeOffset()))];
    }

    private static Guid? Nullable(JsonElement row, string name) =>
        row.GetProperty(name).ValueKind == JsonValueKind.Null ? null : row.GetProperty(name).GetGuid();

    internal Task<long> CountAsync(string table, string? where = null) =>
        Fixture.ScalarAsync<long>(Database, $"select count(*) from public.{table} where org_id = '{Org:D}'" + (where is null ? string.Empty : " and " + where));

    // ---------------------------------------------------------------- report ingest

    internal static string Junit(params (string Classname, string Name)[] cases) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><testsuites><testsuite name=\"pytest\" tests=\"" + cases.Length + "\">"
        + string.Concat(cases.Select(item =>
            $"<testcase classname=\"{SecurityElement.Escape(item.Classname)}\" name=\"{SecurityElement.Escape(item.Name)}\" time=\"0.001\"/>"))
        + "</testsuite></testsuites>";

    /// <summary>Stores <paramref name="xml"/> as a ready raw-report artifact on its own execution key and parses it once.</summary>
    internal async Task<(Guid Artifact, ParseRawReportOutcome Outcome)> IngestAsync(string xml, Guid? runId = null)
    {
        var artifact = await SeedArtifactAsync(Encoding.UTF8.GetBytes(xml), runId);

        return (artifact, await ParseAsync(artifact, runId));
    }

    internal async Task<Guid> SeedArtifactAsync(byte[] body, Guid? runId = null)
    {
        var run = runId ?? RunId;
        var artifactId = Guid.CreateVersion7();
        var executionKey = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var key = $"org/{Org:D}/project/{Project:D}/run/{run:D}/attempt/{executionKey}/1/{artifactId:D}";
        var checksum = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(body));
        await _store!.PutAsync(key, body);
        await Fixture.ExecuteAsync(
            Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, checksum, sensitivity, scan_state, state, bytes, failure_code) values "
            + $"('{artifactId:D}', '{Org:D}', '{Project:D}', '{run:D}', '{executionKey}', 1, '{ArtifactKind.RawReport}', "
            + $"'{key}', 'application/xml', '{checksum}', 'normal', 'pending', '{ArtifactState.Ready}', {body.LongLength}, null)");

        return artifactId;
    }

    internal Task<ParseRawReportOutcome> ParseAsync(Guid artifactId, Guid? runId = null) =>
        CreateHandler().ExecuteAsync(new ParseRawReportPayload(runId ?? RunId, artifactId, Producer), Org, Token);

    internal async Task<string> DiscrepanciesAsync(Guid artifactId) =>
        await Fixture.ScalarAsync<string>(Database, $"select discrepancies::text from public.raw_report where artifact_id = '{artifactId:D}'");

    private ParseRawReportHandler CreateHandler()
    {
        var services = _ingest!.Services;

        return new ParseRawReportHandler(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDbContextFactory<EvidenceDbContext>>(),
            services.GetRequiredService<ITenantDb>(),
            services.GetRequiredService<IObjectStorage>(),
            services.GetRequiredService<IReportParserResolver>(),
            new EmulatedChildRunner(services.GetRequiredService<IParsing>()),
            services.GetRequiredService<IOptions<IngestionLimits>>(),
            services.GetServices<IJUnitMapper>(),
            services.GetRequiredService<IServiceScopeFactory>(),
            services.GetRequiredService<IOutboxWriter>(),
            services.GetRequiredService<IAuditTrail>(),
            services.GetRequiredService<TimeProvider>(),
            NullLogger<ParseRawReportHandler>.Instance);
    }

    // ---------------------------------------------------------------- forced overlap

    /// <summary>A superuser transaction holding the row lock of <paramref name="mapping"/> until it is released.</summary>
    internal async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction, int Pid)> HoldRowAsync(Guid mapping)
    {
        var connection = await Fixture.OpenSuperuserAsync(Database);
        var transaction = await connection.BeginTransactionAsync(Token);
        await using (var lockRow = new NpgsqlCommand($"select 1 from public.case_import_identity where id = '{mapping:D}' for update", connection, transaction))
        {
            await lockRow.ExecuteScalarAsync(Token);
        }

        await using var pid = new NpgsqlCommand("select pg_backend_pid()", connection, transaction);

        return (connection, transaction, (int)(await pid.ExecuteScalarAsync(Token))!);
    }

    /// <summary>
    /// Polls until <paramref name="expected"/> backends are queued behind <paramref name="holder"/>. A second waiter
    /// on one row parks behind the first waiter, not behind the holder, so the whole chain is counted.
    /// </summary>
    internal async Task WaitForWaitersAsync(int holder, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await Fixture.ScalarAsync<long>(
                Database,
                $"""
                with recursive queued(pid) as (
                    select pid from pg_stat_activity where datname = current_database() and {holder} = any(pg_blocking_pids(pid))
                    union
                    select a.pid from pg_stat_activity a join queued q on q.pid = any(pg_blocking_pids(a.pid))
                )
                select count(*) from queued
                """);
            if (waiting >= expected)
            {
                return;
            }

            await Task.Delay(25, Token);
        }

        throw new InvalidOperationException($"fewer than {expected} backends ever waited on a lock held by backend {holder}");
    }

    internal static void ShouldBeStatus(ApiAnswer answer, HttpStatusCode status, string? code = null)
    {
        answer.Status.ShouldBe(status, answer.Body.ToString());
        if (code is not null)
        {
            answer.ErrorCode.ShouldBe(code);
        }
    }
}
