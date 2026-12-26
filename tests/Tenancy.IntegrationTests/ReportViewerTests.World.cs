using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Testing;
using Amazon.S3.Model;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.Modules.Evidence.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ReportViewerTests : IClassFixture<SeaweedFsStore>
{
    private const string ContentHost = "reports.viewer-content.test";
    private const string AppHost = "app.evidgate.test";

    private readonly PostgresTenancyFixture _fixture;
    private readonly SeaweedFsStore _store;

    public ReportViewerTests(PostgresTenancyFixture fixture, SeaweedFsStore store)
    {
        _fixture = fixture;
        _store = store;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record Seeded(Guid Id, string ObjectKey);

    /// <summary>One test's tenant, its host over the class bucket, and what the host pulled from the store.</summary>
    private sealed class World(ReportViewerTests owner, TenancyApiFactory host, StoreProbe probe) : IAsyncDisposable
    {
        private readonly List<HttpClient> _clients = [];

        internal TenancyApiFactory Host { get; } = host;

        internal StoreProbe Probe { get; } = probe;

        internal CapturingLoggerProvider Logs { get; } = new();

        internal string Database { get; set; } = string.Empty;

        internal Guid Founder { get; set; }

        internal Guid Org { get; set; }

        internal Guid Project { get; set; }

        internal Guid RunId { get; set; }

        internal HttpClient Client()
        {
            var client = Host.CreateClient();
            _clients.Add(client);
            return client;
        }

        /// <summary>Moves the world to a new organization, with its project and run, on the same host.</summary>
        internal async Task NewTenantAsync()
        {
            using var setup = Host.CreateClient();
            Founder = Guid.CreateVersion7();
            Org = await CreateOrgAsync(setup, Founder, Unique.Slug("viewer"));
            Project = await CreateProjectAsync(setup, Founder, Org, Unique.Slug("viewer-project"));
            RunId = await RunRowSeeder.SeedRunAsync(owner._fixture, Database, Org, projectId: Project);
        }

        /// <summary>Moves the world to a second project of its organization.</summary>
        internal async Task NewProjectAsync()
        {
            using var setup = Host.CreateClient();
            Project = await CreateProjectAsync(setup, Founder, Org, Unique.Slug("viewer-project"));
        }

        /// <summary>An active member of the org holding one built-in role.</summary>
        internal async Task<Guid> AddMemberAsync(string role)
        {
            var user = Guid.CreateVersion7();
            var email = $"member-{user:N}@example.test";
            await owner._fixture.ExecuteAsync(
                Database,
                $"""
                insert into public."user" (id, email) values ('{user:D}', '{email}');
                insert into public.membership (id, org_id, user_id, invited_email, status)
                values (gen_random_uuid(), '{Org:D}', '{user:D}', '{email}', 'active');
                insert into public.membership_role (id, org_id, membership_id, role_id)
                select gen_random_uuid(), '{Org:D}', m.id, r.id
                  from public.membership m, public.role r
                 where m.org_id = '{Org:D}' and m.user_id = '{user:D}' and r.code = '{role}' and r.org_id is null;
                """);
            return user;
        }

        /// <summary>One stored object and the ready artifact row that names it.</summary>
        internal async Task<Seeded> SeedReportAsync(
            byte[] body,
            string sensitivity,
            string kind = ArtifactKind.RawReport,
            string mediaType = "text/html",
            string scanState = "clean")
        {
            var seeded = await SeedRowAsync(body.Length, sensitivity, kind, mediaType, scanState);
            await owner._store.PutAsync(seeded.ObjectKey, body);
            return seeded;
        }

        internal Task<Seeded> SeedTraceAsync(byte[] body, string sensitivity) =>
            SeedReportAsync(body, sensitivity, ArtifactKind.Trace, Zip);

        /// <summary>A file of <paramref name="length"/> bytes, uploaded from a stream that holds none of it.</summary>
        internal async Task<Seeded> SeedLargeReportAsync(
            long length, string kind = ArtifactKind.RawReport, string mediaType = "text/html")
        {
            var seeded = await SeedRowAsync(length, ArtifactSensitivity.Normal, kind, mediaType, "clean");
            using var client = owner._store.CreateClient();
            await client.PutObjectAsync(
                new PutObjectRequest
                {
                    BucketName = owner._store.BucketName,
                    Key = seeded.ObjectKey,
                    InputStream = new FillStream(length),
                    UseChunkEncoding = false,
                },
                Token);
            return seeded;
        }

        internal async Task<ApiAnswer> DownloadUrlAsync(Guid artifact, Guid? user = null) =>
            await Client().SendAsync(
                HttpMethod.Get,
                $"/v1/artifacts/{artifact:D}/download-url",
                TenancyApiFactory.Resolved(user: user ?? Founder, orgHeader: Org));

        internal async Task<Uri> ViewUrlAsync(Guid artifact) =>
            new((await DownloadUrlAsync(artifact)).Body.GetProperty("view_url").GetString()!);

        /// <summary>Opens a viewer address the way a browser does: its host name, its path and query, nothing else.</summary>
        internal async Task<HttpResponseMessage> OpenAsync(
            Uri view,
            HttpClient? client = null,
            HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead,
            string? origin = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, view.PathAndQuery);
            request.Headers.Host = view.Authority;
            if (origin is not null)
            {
                request.Headers.TryAddWithoutValidation("Origin", origin);
            }
            return await (client ?? Client()).SendAsync(request, completion, Token);
        }

        internal Task PutObjectAsync(string key, byte[] body) => owner._store.PutAsync(key, body);

        internal Task DeleteObjectAsync(string key) => owner._store.DeleteAsync(key);

        /// <summary>Changes a row past every trigger and foreign key, as a fault the serving side must survive.</summary>
        internal Task ChangeAsync(string sql) =>
            owner._fixture.ExecuteAsync(
                Database, $"set session_replication_role = replica; {sql}; set session_replication_role = origin;");

        internal async Task<long> AuditCountAsync(string action, Guid artifact)
        {
            await using var connection = await owner._fixture.OpenSuperuserAsync(Database);
            await using var command = new NpgsqlCommand(
                "select count(*) from public.audit_log where org_id = @org and action = @action and object_id = @id",
                connection);
            command.Parameters.AddWithValue("org", Org);
            command.Parameters.AddWithValue("action", action);
            command.Parameters.AddWithValue("id", artifact.ToString("D"));
            return (long)(await command.ExecuteScalarAsync(Token))!;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var client in _clients)
            {
                client.Dispose();
            }

            await Host.DisposeAsync();
        }

        private async Task<Seeded> SeedRowAsync(
            long bytes, string sensitivity, string kind, string mediaType, string scanState)
        {
            var id = Guid.CreateVersion7();
            var executionKey = new string('e', 64);
            var objectKey = $"org/{Org:D}/project/{Project:D}/run/{RunId:D}/attempt/{executionKey}/1/{id:D}";

            await owner._fixture.ExecuteAsync(
                Database,
                "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, "
                + "object_key, media_type, checksum, sensitivity, scan_state, state, bytes) "
                + $"values ('{id:D}', '{Org:D}', '{Project:D}', '{RunId:D}', '{executionKey}', 1, '{kind}', "
                + $"'{objectKey}', '{mediaType}', 'sha256:{new string('b', 64)}', '{sensitivity}', '{scanState}', "
                + $"'{ArtifactState.Ready}', {bytes})");

            return new Seeded(id, objectKey);
        }
    }

    /// <param name="sockets">Real loopback sockets, so a stalled or dropped read is the server's too.</param>
    private async Task<World> StartAsync(
        bool viewer = true, int maxStreams = 16, int perOrg = 4, int timeout = 300, bool sockets = false,
        bool traces = true)
    {
        var database = await _fixture.SharedDatabaseAsync();
        var settings = _store.Configuration();
        if (viewer)
        {
            settings["EVIDGATE:Viewer:ContentOrigin"] = "https://" + ContentHost;
            settings["EVIDGATE:Viewer:AppOrigin"] = "https://" + AppHost;
            settings["EVIDGATE:Viewer:TraceOrigin"] = traces ? "https://" + TraceBase : null;
            settings["EVIDGATE:VIEWER:KEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            settings["EVIDGATE:Viewer:MaxStreams"] = $"{maxStreams}";
            settings["EVIDGATE:Viewer:MaxStreamsPerOrg"] = $"{perOrg}";
            settings["EVIDGATE:Viewer:StreamTimeoutSeconds"] = $"{timeout}";
        }

        var probe = new StoreProbe();
        World? world = null;
        var host = TenancyApiFactory.RealResolver(
            _fixture.AppConnectionString(database),
            settings,
            services =>
            {
                var real = services.Last(service => service.ServiceType == typeof(IObjectStorageStreaming));
                services.Remove(real);
                services.AddSingleton<IObjectStorageStreaming>(provider => new ProbedStorage(
                    (IObjectStorageStreaming)real.ImplementationFactory!(provider), probe));
                services.AddLogging(logging => logging.AddProvider(world!.Logs));
            });
        world = new World(this, host, probe) { Database = database };
        if (sockets)
        {
            host.UseKestrel(0);
        }

        await world.NewTenantAsync();
        return world;
    }
}

/// <summary>The bytes and headers the browser proofs serve; the host tests assert the real answer equals them.</summary>
internal sealed record ViewerFixture(string Prefix, Dictionary<string, string> Headers)
{
    public static ViewerFixture Load() =>
        JsonSerializer.Deserialize<ViewerFixture>(
            File.ReadAllText(Path.Combine(RepositoryPaths.RepoRoot, "apps", "web", "e2e", "viewer", "report-response.json")),
            JsonSerializerOptions.Web)!;
}

/// <summary>What the host took from the store, and whether it let go of it.</summary>
internal sealed class StoreProbe
{
    private long _pulled;
    private int _open;

    public long Pulled => Interlocked.Read(ref _pulled);

    public int Open => Volatile.Read(ref _open);

    public void Opened() => Interlocked.Increment(ref _open);

    public void Closed() => Interlocked.Decrement(ref _open);

    public void Read(int count) => Interlocked.Add(ref _pulled, count);
}

/// <summary>The real store, with each open object counted.</summary>
internal sealed class ProbedStorage(IObjectStorageStreaming inner, StoreProbe probe) : IObjectStorageStreaming
{
    public async Task<ObjectReadHandle?> OpenReadAsync(string objectKey, CancellationToken cancellationToken)
    {
        var handle = await inner.OpenReadAsync(objectKey, cancellationToken);
        if (handle is null)
        {
            return null;
        }

        probe.Opened();
        return new ObjectReadHandle(new ProbedStream(handle, probe), handle.Length, Stream.Null);
    }

    private sealed class ProbedStream(ObjectReadHandle handle, StoreProbe probe) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await handle.Content.ReadAsync(buffer, cancellationToken);
            probe.Read(read);
            return read;
        }

        public override async ValueTask DisposeAsync()
        {
            await handle.DisposeAsync();
            probe.Closed();
            await base.DisposeAsync();
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A seekable stream of one repeated byte, so a large upload is never held in memory.</summary>
internal sealed class FillStream(long length) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position { get; set; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var take = (int)Math.Min(count, length - Position);
        buffer.AsSpan(offset, take).Fill((byte)'a');
        Position += take;
        return take;
    }

    public override long Seek(long offset, SeekOrigin origin) =>
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => length + offset,
        };

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
