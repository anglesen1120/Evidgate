using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One org with a project and a feature node, a real PostgreSQL, a real SeaweedFS store and the HTTP host, plus the
/// calls of the member upload routes (<c>/v1/projects/{p}/authoring/inputs</c>) and plain reads of the rows they leave.
/// The founder of the org is its tenant admin: she holds <c>authoring:generate</c> and <c>authoring:read</c>.
/// </summary>
internal sealed class AuthoringInputUploadWorld(
    TenancyApiFactory api,
    HttpClient client,
    PostgresTenancyFixture fixture,
    SeaweedFsStore store,
    string database,
    Guid user,
    Guid org,
    Guid project,
    Guid node) : IAsyncDisposable
{
    internal const string DocxType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    internal const string PdfType = "application/pdf";
    internal const string PngType = "image/png";
    internal const string Document = "requirement_document";
    internal const string Image = "requirement_image";

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    internal TenancyApiFactory Api => api;

    internal HttpClient Client => client;

    internal PostgresTenancyFixture Fixture => fixture;

    internal SeaweedFsStore Store => store;

    internal string Database => database;

    internal Guid User => user;

    internal Guid Org => org;

    internal Guid Project => project;

    internal Guid Node => node;

    /// <summary>The org's founder, a tenant admin.</summary>
    internal Action<HttpRequestHeaders> Founder => As(user);

    internal Action<HttpRequestHeaders> As(Guid member, Guid? orgHeader = null) =>
        TenancyApiFactory.Resolved(user: member, orgHeader: orgHeader ?? org);

    internal string InputsPath(Guid? forProject = null) => $"/v1/projects/{forProject ?? project}/authoring/inputs";

    internal static async Task<AuthoringInputUploadWorld> StartAsync(
        PostgresTenancyFixture fixture,
        SeaweedFsStore store,
        Action<IServiceCollection>? services = null,
        IReadOnlyDictionary<string, string?>? extraConfiguration = null,
        bool ci = false)
    {
        var database = await fixture.SharedDatabaseAsync();
        var configuration = store.Configuration();
        foreach (var (key, value) in extraConfiguration ?? new Dictionary<string, string?>())
        {
            configuration[key] = value;
        }

        var connection = fixture.AppConnectionString(database);
        var api = ci
            ? TenancyApiFactory.Ci(connection, configuration)
            : TenancyApiFactory.RealResolver(connection, configuration, services);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("input"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("docs"));
        var module = await CreateNodeAsync(client, user, org, project, new { kind = "module", title = "Specifications" });
        var feature = await CreateNodeAsync(
            client, user, org, project, new { parent_id = module, kind = "feature", title = "Checkout" });
        var category = await CreateNodeAsync(
            client, user, org, project, new { parent_id = feature, kind = "category", title = "Cart" });

        return new(api, client, fixture, store, database, user, org, project, category);
    }

    private static async Task<Guid> CreateNodeAsync(
        HttpClient client, Guid user, Guid org, Guid project, object body)
    {
        var created = await client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{project}/authoring/nodes",
            TenancyApiFactory.Resolved(user: user, orgHeader: org),
            body,
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id("node_id");
    }

    internal static string Sha(byte[] body) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(body));

    /// <summary>A PNG: the eight signature bytes, then filler that is not a hex run.</summary>
    internal static byte[] Png(int filler = 64) => [.. PngSignature, .. new byte[filler].Select(_ => (byte)'z')];

    /// <summary>Bytes of the right length that carry no known signature.</summary>
    internal static byte[] Plain(int length) => [.. new byte[length].Select(_ => (byte)'z')];

    internal Task<ApiAnswer> MintAsync(
        string kind,
        string mediaType,
        byte[] body,
        Action<HttpRequestHeaders>? caller = null,
        string? fileName = null,
        long? declaredBytes = null,
        string? checksum = null,
        Guid? forProject = null)
    {
        var request = new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["media_type"] = mediaType,
            ["bytes"] = declaredBytes ?? body.LongLength,
            ["sha256"] = checksum ?? Sha(body),
        };
        if (fileName is not null)
        {
            request["file_name"] = fileName;
        }

        return client.SendAsync(
            HttpMethod.Post, InputsPath(forProject) + "/upload-url", caller ?? Founder, request, NewKey());
    }

    /// <summary>Sends the bytes to the presigned URL with the headers the mint signed, as a browser would.</summary>
    internal static async Task<HttpStatusCode> PutAsync(ApiAnswer minted, byte[] body)
    {
        using var http = new HttpClient();
        using var message = new HttpRequestMessage(HttpMethod.Put, minted.Text("upload_url"))
        {
            Content = new ByteArrayContent(body),
        };
        foreach (var header in minted.Body.GetProperty("required_headers").EnumerateObject())
        {
            if (string.Equals(header.Name, "Content-Length", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = header.Value.GetString()!;
            if (!message.Headers.TryAddWithoutValidation(header.Name, value))
            {
                message.Content.Headers.TryAddWithoutValidation(header.Name, value);
            }
        }

        using var response = await http.SendAsync(message, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    internal Task<ApiAnswer> CompleteAsync(
        Guid artifact, Action<HttpRequestHeaders>? caller = null, string? key = null, Guid? forProject = null) =>
        client.SendAsync(
            HttpMethod.Post, $"{InputsPath(forProject)}/{artifact}/complete", caller ?? Founder, null, key ?? NewKey());

    internal Task<ApiAnswer> GetAsync(Guid artifact, Action<HttpRequestHeaders>? caller = null, Guid? forProject = null) =>
        client.SendAsync(HttpMethod.Get, $"{InputsPath(forProject)}/{artifact}", caller ?? Founder);

    /// <summary>Mints, puts the exact bytes and completes as the founder; the three answers must all succeed.</summary>
    internal Task<(Guid Artifact, ApiAnswer Completed)> UploadAsync(string kind, string mediaType, byte[] body) =>
        UploadWithNameAsync(kind, mediaType, body, fileName: null);

    internal async Task<(Guid Artifact, ApiAnswer Completed)> UploadWithNameAsync(
        string kind, string mediaType, byte[] body, string? fileName)
    {
        var minted = await MintAsync(kind, mediaType, body, fileName: fileName);
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        (await PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue("the signed PUT must reach the store");
        var artifact = minted.Id("artifact_id");
        var completed = await CompleteAsync(artifact);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        return (artifact, completed);
    }

    internal Task<ApiAnswer> CreateIntakeAsync(object body) =>
        client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{project}/authoring/intakes", Founder, body, NewKey());

    internal Task<T> ScalarAsync<T>(string sql) => fixture.ScalarAsync<T>(database, sql);

    internal Task<string?> ColumnAsync(Guid artifact, string column) =>
        fixture.ScalarAsync<string?>(database, $"select {column}::text from public.artifact where id = '{artifact}'");

    internal Task<int> RowsAsync(Guid? forProject = null) =>
        fixture.ScalarAsync<int>(
            database,
            $"select count(*)::int from public.artifact where org_id = '{org}' and project_id = '{forProject ?? project}'");

    internal Task<int> AuditAsync(string action, Guid artifact) =>
        fixture.ScalarAsync<int>(
            database,
            $"select count(*)::int from public.audit_log where org_id = '{org}' and action = '{action}' and object_id = '{artifact}'");

    internal async Task<string> FinalKeyAsync(Guid artifact) =>
        (await ColumnAsync(artifact, "object_key"))!;

    internal string StagingKey(Guid artifact) => $"pending/{org}/{artifact}";

    internal string InputKey(Guid artifact) => $"org/{org}/project/{project}/input/{artifact}";

    /// <summary>A second org with one project, made through the real routes; its founder is the returned user.</summary>
    internal async Task<(Guid User, Guid Org, Guid Project)> OtherOrgAsync()
    {
        var other = Guid.CreateVersion7();
        var otherOrg = await CreateOrgAsync(client, other, Unique.Slug("rival"));
        var otherProject = await CreateProjectAsync(client, other, otherOrg, Unique.Slug("rival-docs"));
        return (other, otherOrg, otherProject);
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await api.DisposeAsync();
    }
}

internal static class HttpStatusCodeExtensions
{
    internal static bool IsSuccessStatusCode(this HttpStatusCode status) => (int)status is >= 200 and <= 299;
}
