using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Evidgate.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A dedicated-database world with the production parse queue, task consumer and real out-of-process parser child
/// composed over the host's own worker data source, plus helpers that seed a ready raw-report artifact and its
/// <c>artifact_parse</c> task row for two orgs.
/// </summary>
internal sealed class HostileParseWorld : IAsyncDisposable
{
    private const string ExecutionKey =
        "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly PostgresTenancyFixture _fixture;
    private readonly SeaweedFsStore _store;
    private readonly DedicatedDatabase _owned;

    private HostileParseWorld(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        DedicatedDatabase owned,
        TenancyApiFactory host,
        Guid org,
        Guid project,
        Guid otherOrg,
        Guid otherProject)
    {
        _fixture = fixture;
        _store = store;
        _owned = owned;
        Host = host;
        Org = org;
        Project = project;
        OtherOrg = otherOrg;
        OtherProject = otherProject;
    }

    internal TenancyApiFactory Host { get; }

    internal Guid Org { get; }

    internal Guid Project { get; }

    internal Guid OtherOrg { get; }

    internal Guid OtherProject { get; }

    internal string Database => _owned.Name;

    internal static async Task<HostileParseWorld> StartAsync(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        TenancyHostPool hosts,
        IReadOnlyDictionary<string, string?>? extraSettings = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var owned = await fixture.CreateDedicatedDatabaseAsync();
        try
        {
            Guid org;
            Guid project;
            Guid otherOrg;
            Guid otherProject;
            await using (var setupHost = hosts.RealResolver(owned.Name))
            {
                using var setup = setupHost.CreateClient();
                var user = Guid.CreateVersion7();
                org = await CreateOrgAsync(setup, user, Unique.Slug("hostile-a"));
                project = await CreateProjectAsync(setup, user, org, Unique.Slug("project-a"));
                var otherUser = Guid.CreateVersion7();
                otherOrg = await CreateOrgAsync(setup, otherUser, Unique.Slug("hostile-b"));
                otherProject = await CreateProjectAsync(setup, otherUser, otherOrg, Unique.Slug("project-b"));
            }

            var settings = store.Configuration();
            settings["EVIDGATE:PARSE:OUTOFPROCESS"] = "true";
            settings["EVIDGATE:PARSE:CHILDPATH"] = ParseChildAssembly.Locate();
            if (extraSettings is not null)
            {
                foreach (var pair in extraSettings)
                {
                    settings[pair.Key] = pair.Value;
                }
            }

            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var host = TenancyApiFactory.WithPrincipal(
                fixture.AppConnectionString(owned.Name),
                org,
                project,
                RequestPrincipal.Service(projectScope: null, [Permissions.Artifact.Write], credentialId: IngestTestWorld.OwnerId),
                settings,
                services =>
                {
                    services.AddEvidgateTasks(configuration).WithoutPurgeLeaseGuard();
                    services.AddParseRunner(configuration);
                    configureServices?.Invoke(services);
                });

            return new HostileParseWorld(fixture, store, owned, host, org, project, otherOrg, otherProject);
        }
        catch
        {
            await owned.DisposeAsync();
            throw;
        }
    }

    /// <summary>Stores one ready raw-report artifact's bytes and inserts its artifact row.</summary>
    internal async Task<Guid> SeedReadyArtifactAsync(Guid org, Guid project, byte[] bytes, string mediaType = "application/xml")
    {
        var runId = await RunRowSeeder.SeedRunAsync(_fixture, Database, org, projectId: project);
        var artifactId = Guid.CreateVersion7();
        var key = $"org/{org:D}/project/{project:D}/run/{runId:D}/attempt/{ExecutionKey}/1/{artifactId:D}";
        await _store.PutAsync(key, bytes);
        var checksum = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

        await _fixture.ExecuteAsync(
            Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, checksum, sensitivity, scan_state, state, bytes, failure_code) "
            + $"values ('{artifactId:D}', '{org:D}', '{project:D}', '{runId:D}', '{ExecutionKey}', 1, 'raw_report', "
            + $"'{key}', '{mediaType}', '{checksum}', 'normal', 'pending', 'ready', "
            + $"{bytes.LongLength.ToString(CultureInfo.InvariantCulture)}, null)");

        return artifactId;
    }

    /// <summary>Inserts one queued <c>artifact_parse</c> row on the fair parse queue.</summary>
    internal async Task<Guid> EnqueueParseAsync(Guid org, Guid artifactId, bool older)
    {
        var taskId = Guid.CreateVersion7();
        var payload = JsonSerializer.Serialize(new Dictionary<string, string> { ["artifact_id"] = artifactId.ToString("D") });
        var availableAt = older ? "now() - interval '1 minute'" : "now()";
        await _fixture.ExecuteAsync(
            Database,
            "insert into public.task (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, "
            + "max_attempts, available_at) values "
            + $"('{taskId:D}', '{org:D}', '{ParseQueueSettings.QueueName}', 'artifact_parse', '{payload}'::jsonb, "
            + $"'{ParseQueueSettings.QueueName}:{taskId:N}', 'queued', 0, 5, {availableAt})");
        return taskId;
    }

    internal Task<T> ScalarAsync<T>(string sql) => _fixture.ScalarAsync<T>(Database, sql);

    internal Task ExecuteAsync(string sql) => _fixture.ExecuteAsync(Database, sql);

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _owned.DisposeAsync();
    }
}
