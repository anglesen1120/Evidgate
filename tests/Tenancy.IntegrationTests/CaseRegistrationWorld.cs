using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One tenant (a founder, an org and two projects) on a real CI host over the shared migrated database, with the
/// ingest tokens, bearers, body builders, row snapshots and reads the case-registration suites share.
/// </summary>
internal sealed class CaseRegistrationWorld : IAsyncDisposable
{
    internal static readonly string[] CatalogTables =
    [
        "test_case",
        "test_revision",
        "case_import_identity",
        "case_identity_source",
        "case_rename_history",
        "suite",
        "suite_revision",
        "suite_member",
        "variant",
        "case_dependency",
        "audit_log",
    ];

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyApiFactory _api;
    private readonly HttpClient _client;

    private CaseRegistrationWorld(
        PostgresTenancyFixture fixture,
        string database,
        TenancyApiFactory api,
        HttpClient client,
        Guid user,
        Guid org,
        Guid project,
        Guid sibling)
    {
        _fixture = fixture;
        Database = database;
        _api = api;
        _client = client;
        User = user;
        Org = org;
        Project = project;
        Sibling = sibling;
    }

    internal string Database { get; }

    internal Guid User { get; }

    internal Guid Org { get; }

    internal Guid Project { get; }

    internal Guid Sibling { get; }

    internal Action<HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

    internal HttpClient Client => _client;

    internal static async Task<CaseRegistrationWorld> StartAsync(PostgresTenancyFixture fixture)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.Ci(fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("cat"));
        var project = await CreateProjectAsync(client, user, org, "checkout");
        var sibling = await CreateProjectAsync(client, user, org, Unique.Slug("sibling"));

        return new CaseRegistrationWorld(fixture, database, api, client, user, org, project, sibling);
    }

    /// <summary>An org with a project and its founder, for a second tenant.</summary>
    internal async Task<(Guid User, Guid Org, Guid Project)> NewTenantAsync()
    {
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(_client, user, Unique.Slug("rival"));
        var project = await CreateProjectAsync(_client, user, org, "theirs");

        return (user, org, project);
    }

    internal static string Annotated(string id, string? body = null) => $"// evidgate.id: {id}\n{body ?? "test('x', () => {});"}";

    internal static string Body(string commitSha, IEnumerable<(string Path, string Content)> files, string? manifest = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["commit_sha"] = commitSha,
            ["files"] = files.Select(file => new Dictionary<string, string> { ["path"] = file.Path, ["content"] = file.Content }).ToArray(),
        };
        if (manifest is not null)
        {
            payload["suites_manifest"] = manifest;
        }

        return JsonSerializer.Serialize(payload);
    }

    internal static string Manifest(params (string Slug, string Name, string[] Ids)[] suites) =>
        "version: 1\nsuites:\n"
        + string.Concat(suites.Select(suite =>
            $"  - slug: {suite.Slug}\n    name: {suite.Name}\n    members:\n"
            + string.Concat(suite.Ids.Select((id, index) => $"      - evidgate.id: {id}\n        ref: m{index}\n"))));

    /// <summary>Mints an ingest token of <paramref name="project"/> (default scopes when none are named).</summary>
    internal async Task<(string Secret, Guid TokenId)> MintAsync(
        Guid project,
        string[]? scopes = null,
        Action<HttpRequestHeaders>? caller = null)
    {
        var body = new Dictionary<string, object?> { ["name"] = "ci" };
        if (scopes is { Length: > 0 })
        {
            body["scopes"] = scopes;
        }

        var created = await _client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{project}/ingest-tokens", caller ?? Admin, body);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        return (created.Text("secret")!, created.Body.GetProperty("token").GetProperty("id").GetGuid());
    }

    /// <summary>The bearer a fresh exchange of a token with <paramref name="scopes"/> mints, and the token's id.</summary>
    internal async Task<(string Token, Guid TokenId)> BearerTokenAsync(Guid project, params string[] scopes)
    {
        var (secret, id) = await MintAsync(project, scopes);
        var exchanged = await IngestBearer.ExchangeAsync(_client, secret);
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);

        return (exchanged.Text("token")!, id);
    }

    /// <summary>A client carrying the bearer a fresh exchange of a token with <paramref name="scopes"/> mints.</summary>
    internal async Task<(HttpClient Client, Guid TokenId)> BearerAsync(Guid project, params string[] scopes)
    {
        var (token, id) = await BearerTokenAsync(project, scopes);

        return (IngestBearer.WithBearer(_api, token), id);
    }

    internal static Action<HttpRequestHeaders> WithBearer(string token) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    internal async Task<ApiAnswer> PushAsync(
        HttpClient client,
        Action<HttpRequestHeaders>? caller,
        string json,
        Guid? project = null) =>
        await client.SendRawAsync(
            HttpMethod.Post, $"/v1/projects/{project ?? Project}/case-registrations", caller ?? (_ => { }), json);

    internal Task<long> CountAsync(string table) =>
        _fixture.ScalarAsync<long>(Database, $"select count(*) from public.{table} where org_id = '{Org:D}'");

    internal async Task<Dictionary<string, long>> SnapshotAsync()
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in CatalogTables)
        {
            counts[table] = await CountAsync(table);
        }

        return counts;
    }

    /// <summary><c>action|object_type|object_id|project_id|actor_type</c> of the org's audit rows, oldest first.</summary>
    internal Task<IReadOnlyList<string>> AuditAsync() =>
        _fixture.ColumnAsync<string>(
            Database,
            "select action || '|' || coalesce(object_type, '') || '|' || coalesce(object_id::text, '') || '|' "
            + "|| coalesce(project_id::text, '') || '|' || actor_type from public.audit_log "
            + $"where org_id = '{Org:D}' order by seq");

    internal async Task<ApiAnswer> SuiteAsync(Guid suite)
    {
        var answer = await _client.SendAsync(HttpMethod.Get, $"/v1/suites/{suite:D}", Admin);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

        return answer;
    }

    internal async Task<ApiAnswer> RevisionAsync(Guid revision)
    {
        var answer = await _client.SendAsync(HttpMethod.Get, $"/v1/suite-revisions/{revision:D}", Admin);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);

        return answer;
    }

    internal static IReadOnlyList<(string Path, string Reason)> Details(ApiAnswer answer) =>
    [
        .. answer.Body.GetProperty("error").GetProperty("details").EnumerateArray()
            .Select(detail => (
                detail.TryGetProperty("path", out var path) ? path.GetString() ?? string.Empty : string.Empty,
                detail.GetProperty("reason").GetString() ?? string.Empty)),
    ];

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _api.DisposeAsync();
    }
}
