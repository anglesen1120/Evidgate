using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Project API tokens presented as <c>Authorization: Bearer evg_...</c> through the real Api host, pipeline,
/// tenant resolution and migrated PostgreSQL. Every assertion is grounded in the host's refusal/error envelope.
/// </summary>
[Collection(ExclusiveTenancySuite.Name)]
[Trait("Category", "Docker")]
public sealed partial class ApiTokenBearerTests : IAsyncLifetime
{
    private const string RunRead = "run:read";
    private const string DecisionRead = "decision:read";
    private const string ArtifactRead = "artifact:read";

    private readonly PostgresTenancyFixture _fixture;
    private DedicatedDatabase? _dedicated;
    private string _database = string.Empty;

    public ApiTokenBearerTests(PostgresTenancyFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _dedicated = await _fixture.CreateDedicatedDatabaseAsync();
        _database = _dedicated.Name;
    }

    public async ValueTask DisposeAsync()
    {
        if (_dedicated is not null)
        {
            await _dedicated.DisposeAsync();
        }
    }

    private sealed record CreatedToken(Guid Id, string Value, string Prefix);

    private sealed class World(
        TenancyApiFactory api,
        HttpClient client,
        Guid founder,
        Guid org,
        Guid project,
        Guid otherProject) : IAsyncDisposable
    {
        internal TenancyApiFactory Api { get; } = api;

        internal HttpClient Client { get; } = client;

        internal Guid Founder { get; } = founder;

        internal Guid Org { get; } = org;

        internal Guid Project { get; } = project;

        internal Guid OtherProject { get; } = otherProject;

        internal Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: Founder, orgHeader: Org);

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            return Api.DisposeAsync();
        }
    }

    private async Task<World> StartAsync(IReadOnlyDictionary<string, string?>? extra = null)
    {
        var api = TenancyApiFactory.Ci(_fixture.AppConnectionString(_database), HostConfiguration(extra));
        var client = api.CreateClient();
        var founder = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, founder, Unique.Slug("bearer"));
        var project = await CreateProjectAsync(client, founder, org, "checkout");
        var otherProject = await CreateProjectAsync(client, founder, org, Unique.Slug("other-project"));
        return new World(api, client, founder, org, project, otherProject);
    }

    private static Dictionary<string, string?> HostConfiguration(
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        var configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["EVIDGATE:Object:Bucket"] = "evidgate-staging",
            ["EVIDGATE:Object:Region"] = "us-east-1",
            ["EVIDGATE:Object:Endpoint"] = "http://127.0.0.1:9",
            ["EVIDGATE:Object:ForcePathStyle"] = "true",
            ["EVIDGATE:OBJECT:ACCESSKEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)),
            ["EVIDGATE:OBJECT:SECRETKEY"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)),
        };

        if (extra is not null)
        {
            foreach (var pair in extra)
            {
                configuration[pair.Key] = pair.Value;
            }
        }

        return configuration;
    }

    private static async Task<CreatedToken> CreateTokenAsync(
        World world,
        string[] permissions,
        Guid? user = null,
        string label = "bearer")
    {
        var caller = TenancyApiFactory.Resolved(user: user ?? world.Founder, orgHeader: world.Org);
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            caller,
            new { name = label, permissions, expires_at = DateTimeOffset.UtcNow.AddDays(2) });
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return new CreatedToken(answer.Id(), answer.Text("token")!, answer.Text("prefix")!);
    }

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static Task<ApiAnswer> GetAsTokenAsync(World world, string path, string token) =>
        world.Client.SendAsync(HttpMethod.Get, path, Bearer(token));

    // The secret is base64url, so it may hold '_' itself: take its fixed length from the end.
    private static string SecretOf(string token) => token[^43..];

    private static string ErrorShape(ApiAnswer answer)
    {
        answer.Body.TryGetProperty("error", out var error).ShouldBeTrue();
        return string.Join(
            "|",
            error.EnumerateObject()
                .Where(property => property.Name != "request_id")
                .OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => $"{property.Name}={property.Value.GetRawText()}"));
    }

    private static void ShouldBeSameRefusal(ApiAnswer actual, ApiAnswer expected)
    {
        actual.Status.ShouldBe(expected.Status);
        ErrorShape(actual).ShouldBe(ErrorShape(expected));
    }

    private Task<Guid> MembershipIdAsync(Guid org, Guid user) =>
        _fixture.ScalarAsync<Guid>(
            _database,
            $"select id from public.membership where org_id = '{org:D}' and user_id = '{user:D}'");

    private async Task<Guid> SeedRunAsync(World world, Guid project) =>
        await RunRowSeeder.SeedRunAsync(_fixture, _database, world.Org, projectId: project);
}
