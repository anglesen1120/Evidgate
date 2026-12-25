using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>One enrolled agent of one pool, with the access token the real exchange route minted for it.</summary>
internal sealed record LeaseAgent(Guid IdentityId, Guid PoolId, ECDsa Key, string Token);

/// <summary>One stored job as the superuser reads it.</summary>
internal sealed record JobRow(string State, int Epoch, int Version);

/// <summary>One stored lease as the superuser reads it.</summary>
internal sealed record LeaseRow(
    Guid Id, Guid JobId, Guid IdentityId, int Epoch, string Outcome, DateTime HeartbeatAt, DateTime ExpiresAt, int Version);

/// <summary>
/// The job-lease suites' arrange and observe helpers: two organizations from <see cref="JobSpecTestWorld"/>, the real
/// host with agent authentication, agents enrolled by owner SQL with real P-256 keys, and jobs inserted queued with a
/// document written by the production writer (no production code creates a job yet).
/// </summary>
internal sealed partial class JobLeaseWorld : IAsyncDisposable
{
    private readonly PostgresTenancyFixture _fixture;
    private readonly Dictionary<Guid, (Guid Org, Guid Membership)> _pools = [];
    private int _shard;

    private JobLeaseWorld(PostgresTenancyFixture fixture, JobSpecTestWorld specs, TenancyApiFactory host, Guid admin)
    {
        _fixture = fixture;
        Specs = specs;
        Host = host;
        Client = host.CreateClient();
        Admin = admin;
    }

    internal JobSpecTestWorld Specs { get; }

    internal TenancyApiFactory Host { get; }

    internal HttpClient Client { get; }

    /// <summary>A <c>tenant_admin</c> of <see cref="Org"/>, for the member routes a case races against.</summary>
    internal Guid Admin { get; }

    internal string Database => Specs.Database;

    internal Guid Org => Specs.Org;

    internal Guid Project => Specs.Project;

    internal Guid ForeignOrg => Specs.ForeignOrg;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<JobLeaseWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool hosts,
        IReadOnlyDictionary<string, string?>? settings = null,
        string? database = null)
    {
        var specs = await JobSpecTestWorld.StartAsync(fixture, hosts, database: database);
        var admin = await SeedMemberAsync(fixture, specs.Database, specs.Org);
        var host = TenancyApiFactory.Ci(fixture.AppConnectionString(specs.Database), settings);

        return new JobLeaseWorld(fixture, specs, host, admin.User);
    }

    /// <summary>One pool of <paramref name="org"/> (the main organization unless named).</summary>
    internal async Task<Guid> SeedPoolAsync(Guid? org = null, string state = "active")
    {
        var owner = org ?? Org;
        var id = Guid.CreateVersion7();
        var membership = await SeedMemberAsync(_fixture, Database, owner);
        await _fixture.ExecuteAsync(
            Database,
            $"""
             insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability, state)
             values ('{id}', '{owner}', 'pool-{id.ToString("N")[20..]}', 100, jsonb_build_object(), '{state}')
             """);
        _pools[id] = (owner, membership.Membership);

        return id;
    }

    internal Task DisablePoolAsync(Guid pool) =>
        _fixture.ExecuteAsync(Database, $"update public.agent_pool set state = 'disabled' where id = '{pool}'");

    /// <summary>Enrols one identity of <paramref name="pool"/> and exchanges its signed assertion for a token.</summary>
    internal async Task<LeaseAgent> SeedAgentAsync(Guid pool)
    {
        var (org, membership) = _pools[pool];
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            Database,
            $"""
             insert into public.service_identity (id, org_id, pool_id, name, public_key, expires_at, created_by)
             values ('{id}', '{org}', '{pool}', 'agent-{id.ToString("N")[20..]}',
                     '\x{Convert.ToHexString(key.ExportSubjectPublicKeyInfo())}', now() + interval '30 days', '{membership}')
             """);

        var response = await Client.SendAsync(
            HttpMethod.Post, "/v1/agents/token", _ => { }, new { assertion = SignAssertion(key, id) });
        response.Status.ShouldBe(System.Net.HttpStatusCode.OK, response.Body.GetRawText());

        return new LeaseAgent(id, pool, key, response.Body.GetProperty("token").GetString()!);
    }

    internal Task RevokeAsync(LeaseAgent agent) =>
        _fixture.ExecuteAsync(
            Database, $"update public.service_identity set revoked_at = now() where id = '{agent.IdentityId}'");

    /// <summary>The bearer header of one agent.</summary>
    internal static Action<HttpRequestHeaders> As(LeaseAgent agent) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", agent.Token);

    internal Task<ApiAnswer> ClaimAsync(LeaseAgent agent, string? idempotencyKey = null) =>
        Client.SendAsync(HttpMethod.Post, "/v1/agents/jobs/claim", As(agent), body: null, idempotencyKey ?? NewKey());

    internal Task<ApiAnswer> HeartbeatAsync(
        LeaseAgent agent, Guid jobId, Guid leaseId, int epoch, string? status = null) =>
        Client.SendAsync(
            HttpMethod.Post,
            $"/v1/jobs/{jobId:D}/heartbeat",
            As(agent),
            status is null ? new { lease_id = leaseId, epoch } : new { lease_id = leaseId, epoch, status });

    /// <summary>One run of the main organization's project.</summary>
    internal Task<Guid> SeedRunAsync() => Specs.SeedRunAsync(Specs.SuiteRevision, Specs.EnvironmentRevision);

    /// <summary>
    /// One queued job of <paramref name="pool"/>: a run (unless given), its stored document and the job row, dated
    /// <paramref name="age"/> in the past so a case can order the queue.
    /// </summary>
    internal async Task<Guid> SeedJobAsync(
        Guid pool, bool sideEffecting = false, Guid? runId = null, TimeSpan? age = null, string? specHash = null,
        TimeSpan? queueTimeout = null)
    {
        var (org, _) = _pools[pool];
        var run = runId ?? await SeedRunForAsync(org);
        var hash = specHash ?? await WriteSpecAsync(org, run);
        var id = Guid.CreateVersion7();
        var shard = Interlocked.Increment(ref _shard);
        var timeoutAt = queueTimeout is { } timeout
            ? $"now() + make_interval(secs => {(int)timeout.TotalSeconds})"
            : "null";
        await _fixture.ExecuteAsync(
            Database,
            $"""
             insert into public.job
                 (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
                  run_namespace, created_at, queue_timeout_at)
             values ('{id}', '{org}', '{run}', 'shard-{shard}', '{pool}', jsonb_build_object(), '{hash}',
                     {(sideEffecting ? "true" : "false")}, 'ns-{id:N}',
                     now() - make_interval(secs => {(int)(age ?? TimeSpan.Zero).TotalSeconds}), {timeoutAt})
             """);

        return id;
    }

    internal Task<Guid> SeedRunForAsync(Guid org) =>
        org == Org
            ? SeedRunAsync()
            : Specs.SeedRunAsync(
                Specs.ForeignOrg, Specs.ForeignProject, Specs.ForeignSuiteRevision, Specs.ForeignEnvironmentRevision);

    private async Task<string> WriteSpecAsync(Guid org, Guid run)
    {
        var spec = org == Org
            ? JobSpecSamples.Valid(run, Specs.SuiteRevision, Specs.EnvironmentRevision)
            : JobSpecSamples.Valid(run, Specs.ForeignSuiteRevision, Specs.ForeignEnvironmentRevision);
        var written = await Specs.WriteAsync(run, spec, org);
        written.IsSuccess.ShouldBeTrue(written.Error?.Message);

        return written.Value;
    }

    /// <summary>Moves a lease's end into the past or future by owner SQL, the only clock a case can move.</summary>
    internal Task SetLeaseEndAsync(Guid leaseId, TimeSpan fromNow) =>
        _fixture.ExecuteAsync(
            Database,
            $"""
             update public.job_lease set expires_at = now() + make_interval(secs => {(int)fromNow.TotalSeconds})
              where id = '{leaseId}'
             """);

    internal async Task<JobRow> JobAsync(Guid jobId)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(Database);
        await using var command = new NpgsqlCommand(
            $"select state, epoch, version from public.job where id = '{jobId}'", connection);
        await using var reader = await command.ExecuteReaderAsync(Token);
        (await reader.ReadAsync(Token)).ShouldBeTrue($"job {jobId} exists");

        return new JobRow(reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    /// <summary>The job's leases, oldest epoch first.</summary>
    internal async Task<List<LeaseRow>> LeasesAsync(Guid jobId)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(Database);
        await using var command = new NpgsqlCommand(
            $"""
             select id, job_id, service_identity_id, epoch, outcome, heartbeat_at, expires_at, version
               from public.job_lease where job_id = '{jobId}' order by epoch
             """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(Token);
        var rows = new List<LeaseRow>();
        while (await reader.ReadAsync(Token))
        {
            rows.Add(new LeaseRow(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetInt32(3), reader.GetString(4),
                reader.GetDateTime(5), reader.GetDateTime(6), reader.GetInt32(7)));
        }

        return rows;
    }

    /// <summary>The run's committed state, as the superuser reads it.</summary>
    internal Task<string> RunStateAsync(Guid runId) =>
        _fixture.ScalarAsync<string>(Database, $"select state from public.run where id = '{runId:D}'");

    /// <summary>The run's committed version, as the superuser reads it.</summary>
    internal Task<int> RunVersionAsync(Guid runId) =>
        _fixture.ScalarAsync<int>(Database, $"select version from public.run where id = '{runId:D}'");

    internal Task<long> CountAsync(string sql) => _fixture.ScalarAsync<long>(Database, sql);

    internal Task ExecuteAsync(string sql) => _fixture.ExecuteAsync(Database, sql);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Host.DisposeAsync();
        await Specs.DisposeAsync();
    }

    private static async Task<(Guid User, Guid Membership)> SeedMemberAsync(
        PostgresTenancyFixture fixture, string database, Guid org)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var email = $"lease-admin-{user:N}@example.test";
        await fixture.ExecuteAsync(
            database,
            $"""
             insert into public."user" (id, email) values ('{user}', '{email}');
             insert into public.membership (id, org_id, user_id, invited_email, status)
             values ('{membership}', '{org}', '{user}', '{email}', 'active');
             insert into public.membership_role (id, org_id, membership_id, role_id)
             select gen_random_uuid(), '{org}', '{membership}', r.id
               from public.role r where r.code = 'tenant_admin' and r.is_builtin;
             """);

        return (user, membership);
    }

    private static string SignAssertion(ECDsa key, Guid identityId)
    {
        var issued = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Segment(new { alg = "ES256", typ = "JWT" });
        var claims = Segment(new
        {
            iss = identityId.ToString("D"),
            sub = identityId.ToString("D"),
            aud = "urn:evidgate:agents:token",
            jti = Guid.CreateVersion7().ToString("D"),
            iat = issued,
            exp = issued + 60,
        });
        var input = header + "." + claims;
        var signature = key.SignData(
            Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        return input + "." + Base64Url(signature);
    }

    private static string Segment(object value) => Base64Url(JsonSerializer.SerializeToUtf8Bytes(value));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
