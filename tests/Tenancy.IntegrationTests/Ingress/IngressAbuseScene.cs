using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace Tenancy.IntegrationTests;

/// <summary>The request budgets a scene configures; the defaults are far above anything a test sends.</summary>
internal sealed record IngressBudgets(
    int OrgRead = 1000, int OrgPresign = 1000, int CallerPresign = 1000, int CiExchange = 30)
{
    /// <summary>Long enough that a window never rolls over while a test runs.</summary>
    internal const int WindowSeconds = 3600;
}

/// <summary>One organization created through the registry routes: its founder and its projects, in creation order.</summary>
internal sealed record IngressOrg(Guid Id, Guid Owner, IReadOnlyList<Guid> Projects);

/// <summary>One committed run of a project with its planned execution keys and one producer slot.</summary>
internal sealed record IngressRun(Guid RunId, IReadOnlyList<string> ExecutionKeys);

/// <summary>Real Api over real PostgreSQL with tiny ingress budgets and one client address for every request;
/// members sign in by header and project tokens are real ingest tokens exchanged for ci_producer bearers.</summary>
internal sealed class IngressAbuseScene : IAsyncDisposable
{
    internal const string ProducerId = "shard-1";
    internal const long Cap = 1024;
    internal const string ZipType = "application/zip";

    /// <summary>Planned executions per seeded run, so a test can address one per request.</summary>
    internal const int PlannedPerRun = 6;

    private static readonly Dictionary<string, string?> ObjectStorage = new(StringComparer.Ordinal)
    {
        ["EVIDGATE:Object:Bucket"] = "evidgate-staging",
        ["EVIDGATE:Object:Region"] = "us-east-1",
        ["EVIDGATE:Object:Endpoint"] = "http://127.0.0.1:9",
        ["EVIDGATE:Object:ForcePathStyle"] = "true",
        ["EVIDGATE:OBJECT:ACCESSKEY"] = "test-access-key",
        ["EVIDGATE:OBJECT:SECRETKEY"] = "test-secret-key",
    };

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyApiFactory _origin;
    private readonly WebApplicationFactory<Program> _host;
    private readonly List<HttpClient> _bearers = [];

    private IngressAbuseScene(
        PostgresTenancyFixture fixture,
        string database,
        TenancyApiFactory origin,
        WebApplicationFactory<Program> host,
        IPAddress address)
    {
        _fixture = fixture;
        Database = database;
        _origin = origin;
        _host = host;
        Address = address;
        Anonymous = host.CreateClient();
    }

    /// <summary>The address every request of the scene comes from.</summary>
    internal IPAddress Address { get; }

    internal string Database { get; }

    /// <summary>A client with no credential of its own; callers add member headers per request.</summary>
    internal HttpClient Anonymous { get; }

    internal static async Task<IngressAbuseScene> StartAsync(PostgresTenancyFixture fixture, IngressBudgets budgets)
    {
        var database = await fixture.SharedDatabaseAsync();

        // A fresh address per scene keeps the shared database's per-address exchange limiter from carrying one
        // test's token exchanges into the next.
        var bytes = Guid.NewGuid().ToByteArray();
        var address = IPAddress.Parse(string.Create(
            CultureInfo.InvariantCulture, $"198.18.{bytes[0]}.{(bytes[1] % 254) + 1}"));

        var configuration = new Dictionary<string, string?>(ObjectStorage, StringComparer.Ordinal)
        {
            ["EVIDGATE:Api:Ingress:OrgReadPermits"] = budgets.OrgRead.ToString(CultureInfo.InvariantCulture),
            ["EVIDGATE:Api:Ingress:OrgReadWindowSeconds"] = IngressBudgets.WindowSeconds.ToString(CultureInfo.InvariantCulture),
            ["EVIDGATE:Api:Ingress:OrgPresignPermits"] = budgets.OrgPresign.ToString(CultureInfo.InvariantCulture),
            ["EVIDGATE:Api:Ingress:CallerPresignPermits"] = budgets.CallerPresign.ToString(CultureInfo.InvariantCulture),
            ["EVIDGATE:Api:Ingress:PresignWindowSeconds"] = IngressBudgets.WindowSeconds.ToString(CultureInfo.InvariantCulture),
            ["EVIDGATE:Identity:RateLimits:CiExchangeLimit"] = budgets.CiExchange.ToString(CultureInfo.InvariantCulture),
        };

        var origin = TenancyApiFactory.Ci(fixture.AppConnectionString(database), configuration);
        try
        {
            var host = origin.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.AddSingleton<IStartupFilter>(new ClientAddressStartupFilter(address))));

            return new IngressAbuseScene(fixture, database, origin, host, address);
        }
        catch
        {
            await origin.DisposeAsync();
            throw;
        }
    }

    /// <summary>Headers of a signed-in member, optionally naming an organization by header.</summary>
    internal static Action<HttpRequestHeaders> Member(Guid user, Guid? orgHeader = null) =>
        TenancyApiFactory.Resolved(user: user, orgHeader: orgHeader);

    /// <summary>An organization with <paramref name="projects"/> projects; only POSTs, so no read budget is spent.</summary>
    internal async Task<IngressOrg> CreateOrgAsync(int projects = 1)
    {
        var owner = Guid.CreateVersion7();
        var org = await RegistryApi.CreateOrgAsync(Anonymous, owner, Unique.Slug("ingress"));
        var ids = new List<Guid>(projects);
        for (var i = 1; i <= projects; i++)
        {
            ids.Add(await RegistryApi.CreateProjectAsync(Anonymous, owner, org, $"p{i}"));
        }

        return new IngressOrg(org, owner, ids);
    }

    /// <summary>An active member of <paramref name="org"/> with no role.</summary>
    internal Task<Guid> AddMemberAsync(IngressOrg org) => RegistryApi.AddMemberAsync(_fixture, Database, org.Id, null);

    /// <summary><c>GET /v1/orgs/{o}/projects</c> as <paramref name="user"/>.</summary>
    internal Task<ApiAnswer> ListProjectsAsync(Guid org, Guid user) =>
        Anonymous.SendAsync(HttpMethod.Get, $"/v1/orgs/{org}/projects", Member(user));

    /// <summary>A client of <paramref name="org"/>'s project <paramref name="project"/> carrying a real ci_producer bearer.</summary>
    internal async Task<HttpClient> BearerAsync(IngressOrg org, int project)
    {
        var (secret, _) = await IngestBearer.CreateTokenAsync(
            Anonymous, Member(org.Owner, org.Id), org.Projects[project], Unique.Slug("pipeline"));
        var client = await IngestBearer.BearerClientAsync(_host, Anonymous, secret);
        _bearers.Add(client);

        return client;
    }

    /// <summary>What <c>upload-url</c> needs in a project: its kind policy and one run with a plan and slot.</summary>
    internal async Task<IngressRun> PrepareUploadAsync(IngressOrg org, int project)
    {
        await using (var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(Database), org.Id))
        {
            (await scope.ExecuteAsync(
                "insert into public.artifact_kind_policy (id, org_id, project_id, kind, max_bytes, media_types, default_sensitivity, capture_enabled) "
                + $"values ('{Guid.CreateVersion7()}', '{org.Id}', '{org.Projects[project]}', 'trace', {Cap}, array['{ZipType}'], 'normal', true)"))
                .ShouldBe(1);
            await scope.CommitAsync();
        }

        return await SeedRunAsync(org, project, running: false);
    }

    /// <summary>One run of the project with <see cref="PlannedPerRun"/> planned executions and one producer slot.</summary>
    internal async Task<IngressRun> SeedRunAsync(IngressOrg org, int project, bool running)
    {
        // The seeder files a run under the org's first project; a later one is moved there with its own parents.
        var plan = await PlannedExecutionSeeder.SeedPlanAsync(_fixture, Database, org.Id, PlannedPerRun);
        if (project != 0)
        {
            await SiblingProjectParents.MoveRunAsync(_fixture, Database, org.Id, plan.RunId, org.Projects[project]);
        }

        await IngestTestWorld.SeedSlotsAsync(_fixture, Database, org.Id, plan.RunId, 1, null);
        if (running)
        {
            await RunStateWalk.MoveAsync(_fixture, Database, plan.RunId, "running");
        }

        return new IngressRun(plan.RunId, [.. plan.Executions.Select(execution => execution.ExecutionKey)]);
    }

    /// <summary><c>POST /v1/artifacts/upload-url</c> for the run's <paramref name="index"/>th planned execution.</summary>
    internal static Task<ApiAnswer> UploadUrlAsync(HttpClient client, IngressRun run, int index) =>
        client.SendAsync(
            HttpMethod.Post,
            "/v1/artifacts/upload-url",
            _ => { },
            new
            {
                run_id = run.RunId,
                producer_id = ProducerId,
                execution_key = run.ExecutionKeys[index],
                attempt_no = 1,
                kind = "trace",
                media_type = ZipType,
                bytes = Cap,

                // Distinct per request so no content-address rule can merge two minted artifacts.
                sha256 = "sha256:" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            },
            RegistryApi.NewKey());

    /// <summary>One <c>POST /v1/runs/{r}/events</c> carrying one event for the run's <paramref name="index"/>th execution.</summary>
    internal static Task<ApiAnswer> EventAsync(HttpClient client, IngressRun run, int index) =>
        client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{run.RunId:D}/events",
            _ => { },
            IngestEventBatchTests.Batch(
                IngestEventBatchTests.Event(Guid.CreateVersion7(), run.ExecutionKeys[index], sequence: index + 1L)));

    internal Task<long> PendingArtifactsAsync(Guid org) =>
        _fixture.ScalarAsync<long>(
            Database, $"select count(*) from public.artifact where org_id = '{org:D}' and state = 'pending_upload'");

    internal Task<long> EventRowsAsync(Guid org, Guid run) =>
        _fixture.ScalarAsync<long>(
            Database, $"select count(*) from public.event where org_id = '{org:D}' and run_id = '{run:D}'");

    /// <summary>A 429 the limiter answered: rate_limited envelope, integer Retry-After inside the window,
    /// a request id, and none of <paramref name="secrets"/> in the body.</summary>
    internal void ShouldBeRateLimited(ApiAnswer answer, params string[] secrets)
    {
        ArgumentNullException.ThrowIfNull(answer);

        answer.Status.ShouldBe(HttpStatusCode.TooManyRequests, answer.Body.GetRawText());
        answer.ErrorCode.ShouldBe("rate_limited");
        answer.Body.GetProperty("error").GetProperty("retryable").GetBoolean().ShouldBeTrue();

        var retryAfter = answer.Headers.GetValues("Retry-After").Single();
        int.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            .ShouldBeTrue($"Retry-After must be whole seconds, got '{retryAfter}'");
        seconds.ShouldBeInRange(1, IngressBudgets.WindowSeconds);
        answer.Headers.GetValues("X-Request-Id").Single().ShouldNotBeNullOrWhiteSpace();

        var body = answer.Body.GetRawText();
        body.ShouldNotContain(Address.ToString(), Case.Insensitive);
        foreach (var secret in secrets)
        {
            body.ShouldNotContain(secret, Case.Insensitive);
        }
    }

    /// <summary>Both spellings of ids (dashed and plain) plus the client address, as strings a body must not hold.</summary>
    internal string[] Forbidden(params Guid[] ids) =>
        [.. ids.SelectMany(id => new[] { id.ToString("D"), id.ToString("N") }), Address.ToString()];

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _bearers)
        {
            client.Dispose();
        }

        Anonymous.Dispose();
        try
        {
            await _host.DisposeAsync();
        }
        finally
        {
            await _origin.DisposeAsync();
        }
    }

    /// <summary>Gives every request the scene's one client address before the Api pipeline sees it.</summary>
    private sealed class ClientAddressStartupFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;
                await nextMiddleware().ConfigureAwait(false);
            });

            next(app);
        };
    }
}
