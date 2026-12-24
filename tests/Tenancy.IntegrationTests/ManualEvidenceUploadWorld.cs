using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// One tenant world for the manual result file routes: a real PostgreSQL, a real SeaweedFS store and the HTTP host,
/// with an open manual run and one run case in the project, in a sibling project and in a foreign organization.
/// The admin member is a tenant admin; she holds <c>manual_run:write</c> and <c>authoring:read</c>.
/// </summary>
internal sealed class ManualEvidenceUploadWorld(
    PostgresTenancyFixture fixture,
    TenancyApiFactory api,
    HttpClient client,
    SeaweedFsStore store,
    string database,
    ManualEvidenceSeed seed,
    Guid admin) : IAsyncDisposable
{
    internal const string Screenshot = "screenshot";
    internal const string PngType = "image/png";
    internal const string DocxType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";

    internal TenancyApiFactory Api => api;

    internal HttpClient Client => client;

    internal SeaweedFsStore Store => store;

    internal string Database => database;

    internal Guid Org => seed.Org;

    internal Guid Project => seed.Project;

    internal Guid RunId => seed.RunId;

    internal Guid RunCaseId => seed.RunCaseId;

    internal Guid SiblingProject => seed.SiblingProject;

    internal Guid SiblingRunId => seed.SiblingRunId;

    internal Guid SiblingRunCaseId => seed.SiblingRunCaseId;

    internal Guid ForeignOrg => seed.ForeignOrg;

    internal Guid ForeignProject => seed.ForeignProject;

    internal Guid ForeignRunId => seed.ForeignRunId;

    internal Guid ForeignRunCaseId => seed.ForeignRunCaseId;

    internal Guid Admin => admin;

    internal Action<HttpRequestHeaders> Founder => As(admin);

    internal Action<HttpRequestHeaders> As(Guid member, Guid? orgHeader = null) =>
        TenancyApiFactory.Resolved(user: member, orgHeader: orgHeader ?? Org);

    internal static string MintPath(Guid run, Guid runCase) => string.Create(
        CultureInfo.InvariantCulture, $"/v1/manual-runs/{run:D}/cases/{runCase:D}/files/upload-url");

    internal static string CompletePath(Guid run, Guid runCase, Guid artifact) => string.Create(
        CultureInfo.InvariantCulture, $"/v1/manual-runs/{run:D}/cases/{runCase:D}/files/{artifact:D}/complete");

    internal Task<ApiAnswer> CloseRunAsync(Guid run) =>
        client.SendAsync(
            HttpMethod.Post,
            string.Create(CultureInfo.InvariantCulture, $"/v1/manual-runs/{run:D}/close"),
            Founder,
            idempotencyKey: Unique.Slug("close"));

    internal static async Task<ManualEvidenceUploadWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool hosts,
        SeaweedFsStore store)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolverConfigured(database, store.Configuration());
        var client = api.CreateClient();
        var seed = ManualEvidenceSeed.Create();
        await fixture.ExecuteAsync(database, seed.Sql(Unique.Slug("manual-file")));
        var admin = await RegistryApi.AddMemberAsync(fixture, database, seed.Org, "tenant_admin");
        return new(fixture, api, client, store, database, seed, admin);
    }

    /// <summary>A member of the org holding the role <paramref name="roleCode"/>.</summary>
    internal Task<Guid> AddMemberAsync(string? roleCode) =>
        RegistryApi.AddMemberAsync(fixture, database, Org, roleCode);

    internal Task<ApiAnswer> MintAsync(
        Guid run,
        Guid runCase,
        string kind,
        string mediaType,
        byte[] body,
        Action<HttpRequestHeaders>? caller = null,
        string? fileName = null,
        long? declaredBytes = null,
        string? checksum = null)
    {
        var request = new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["media_type"] = mediaType,
            ["bytes"] = declaredBytes ?? body.LongLength,
            ["sha256"] = checksum ?? AuthoringInputUploadWorld.Sha(body),
        };
        if (fileName is not null)
        {
            request["file_name"] = fileName;
        }

        return client.SendAsync(
            HttpMethod.Post, MintPath(run, runCase), caller ?? Founder, request, NewKey());
    }

    internal Task<ApiAnswer> CompleteAsync(
        Guid run,
        Guid runCase,
        Guid artifact,
        Action<HttpRequestHeaders>? caller = null,
        string? key = null) =>
        client.SendAsync(
            HttpMethod.Post, CompletePath(run, runCase, artifact), caller ?? Founder, null, key ?? NewKey());

    internal Task<ApiAnswer> DownloadAsync(Guid artifact, Action<HttpRequestHeaders>? caller = null) =>
        client.SendAsync(HttpMethod.Get, $"/v1/artifacts/{artifact:D}/download-url", caller ?? Founder);

    internal Task<ApiAnswer> MetadataAsync(Guid artifact, Action<HttpRequestHeaders>? caller = null) =>
        client.SendAsync(HttpMethod.Get, $"/v1/artifacts/{artifact:D}", caller ?? Founder);

    /// <summary>Mints, puts the bytes and completes; returns the artifact id and the complete answer.</summary>
    internal async Task<(Guid Artifact, ApiAnswer Completed)> UploadAsync(
        byte[] body,
        Action<HttpRequestHeaders>? caller = null,
        Guid? run = null,
        Guid? runCase = null,
        string kind = Screenshot,
        string mediaType = PngType)
    {
        var minted = await MintAsync(run ?? RunId, runCase ?? RunCaseId, kind, mediaType, body, caller, "capture.png");
        ((int)minted.Status).ShouldBeInRange(200, 299, minted.ErrorMessage);
        (await AuthoringInputUploadWorld.PutAsync(minted, body)).IsSuccessStatusCode().ShouldBeTrue("the signed PUT must reach the store");
        var artifact = minted.Id("artifact_id");
        var completed = await CompleteAsync(run ?? RunId, runCase ?? RunCaseId, artifact, caller);
        completed.Status.ShouldBe(HttpStatusCode.OK, completed.ErrorMessage);
        completed.Text("state").ShouldBe("ready");
        return (artifact, completed);
    }

    internal Task ExecuteAsync(string sql) => fixture.ExecuteAsync(Database, sql);

    internal Task<T> ScalarAsync<T>(string sql) => fixture.ScalarAsync<T>(Database, sql);

    internal Task<string?> ColumnAsync(Guid artifact, string column) =>
        fixture.ScalarAsync<string?>(Database, $"select {column}::text from public.artifact where id = '{artifact:D}'");

    internal Task<int> AuditAsync(string action, Guid artifact) =>
        fixture.ScalarAsync<int>(
            Database,
            $"select count(*)::int from public.audit_log where org_id = '{Org:D}' and action = '{action}' and object_id = '{artifact:D}'");

    internal Task<int> DenialAuditsAsync(Guid artifact) =>
        fixture.ScalarAsync<int>(
            Database,
            $"select count(*)::int from public.audit_log where action = 'artifact.download_denied' and object_id = '{artifact:D}'");

    internal static string InputKey(Guid org, Guid project, Guid artifact) => $"org/{org}/project/{project}/input/{artifact}";

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await api.DisposeAsync();
    }
}

/// <summary>The ids of one seeded world: three projects, each with an open manual run and one run case.</summary>
internal sealed record ManualEvidenceSeed(
    Guid Org,
    Guid Project,
    Guid SiblingProject,
    Guid ForeignOrg,
    Guid ForeignProject,
    Guid RunId,
    Guid RunCaseId,
    Guid SiblingRunId,
    Guid SiblingRunCaseId,
    Guid ForeignRunId,
    Guid ForeignRunCaseId)
{
    private const string Hash = "'sha256:' || repeat('a', 64)";

    internal static ManualEvidenceSeed Create() => new(
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        Guid.CreateVersion7());

    internal string Sql(string slug)
    {
        var node = Guid.CreateVersion7();
        var item = Guid.CreateVersion7();
        var manualCase = Guid.CreateVersion7();
        var version = Guid.CreateVersion7();
        var siblingNode = Guid.CreateVersion7();
        var siblingItem = Guid.CreateVersion7();
        var siblingCase = Guid.CreateVersion7();
        var siblingVersion = Guid.CreateVersion7();
        var foreignNode = Guid.CreateVersion7();
        var foreignItem = Guid.CreateVersion7();
        var foreignCase = Guid.CreateVersion7();
        var foreignVersion = Guid.CreateVersion7();

        return $"""
            insert into public.organization (id, name, slug) values
              ('{Org:D}', 'Manual file org', '{slug}-org'),
              ('{ForeignOrg:D}', 'Foreign org', '{slug}-foreign');
            insert into public.project (id, org_id, name, slug) values
              ('{Project:D}', '{Org:D}', 'Manual file project', '{slug}-project'),
              ('{SiblingProject:D}', '{Org:D}', 'Sibling project', '{slug}-sibling'),
              ('{ForeignProject:D}', '{ForeignOrg:D}', 'Foreign project', '{slug}-foreign-project');
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) values
              ('{node:D}', '{Org:D}', '{Project:D}', null, 'module', 'Checkout', 0),
              ('{siblingNode:D}', '{Org:D}', '{SiblingProject:D}', null, 'module', 'Sibling', 0),
              ('{foreignNode:D}', '{ForeignOrg:D}', '{ForeignProject:D}', null, 'module', 'Foreign', 0);
            insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position) values
              ('{item:D}', '{Org:D}', '{Project:D}', '{node:D}', 'Pay by card', 'high', 'active', 'manual', 0),
              ('{siblingItem:D}', '{Org:D}', '{SiblingProject:D}', '{siblingNode:D}', 'Sibling item', 'high', 'active', 'manual', 0),
              ('{foreignItem:D}', '{ForeignOrg:D}', '{ForeignProject:D}', '{foreignNode:D}', 'Foreign item', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source) values
              ('{manualCase:D}', '{Org:D}', '{Project:D}', '{item:D}', 'MAN-001', 'Pay by card', {ManualRunJson.OneStep}::jsonb, 'high', 'approved', 'manual'),
              ('{siblingCase:D}', '{Org:D}', '{SiblingProject:D}', '{siblingItem:D}', 'SIB-001', 'Sibling case', {ManualRunJson.OneStep}::jsonb, 'high', 'approved', 'manual'),
              ('{foreignCase:D}', '{ForeignOrg:D}', '{ForeignProject:D}', '{foreignItem:D}', 'FOR-001', 'Foreign case', {ManualRunJson.OneStep}::jsonb, 'high', 'approved', 'manual');
            insert into public.authoring_version (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source) values
              ('{version:D}', '{Org:D}', '{Project:D}', 'manual_test_case', '{manualCase:D}', 1, gen_random_uuid(), 'create', jsonb_build_object('title', 'Pay by card'), {Hash}, 'manual'),
              ('{siblingVersion:D}', '{Org:D}', '{SiblingProject:D}', 'manual_test_case', '{siblingCase:D}', 1, gen_random_uuid(), 'create', jsonb_build_object('title', 'Sibling case'), {Hash}, 'manual'),
              ('{foreignVersion:D}', '{ForeignOrg:D}', '{ForeignProject:D}', 'manual_test_case', '{foreignCase:D}', 1, gen_random_uuid(), 'create', jsonb_build_object('title', 'Foreign case'), {Hash}, 'manual');
            insert into public.manual_run (id, org_id, project_id, name, build_label) values
              ('{RunId:D}', '{Org:D}', '{Project:D}', 'Checkout run', 'build-1'),
              ('{SiblingRunId:D}', '{Org:D}', '{SiblingProject:D}', 'Sibling run', 'build-1'),
              ('{ForeignRunId:D}', '{ForeignOrg:D}', '{ForeignProject:D}', 'Foreign run', 'build-1');
            insert into public.manual_run_case (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position) values
              ('{RunCaseId:D}', '{Org:D}', '{Project:D}', '{RunId:D}', '{manualCase:D}', '{version:D}', 1),
              ('{SiblingRunCaseId:D}', '{Org:D}', '{SiblingProject:D}', '{SiblingRunId:D}', '{siblingCase:D}', '{siblingVersion:D}', 1),
              ('{ForeignRunCaseId:D}', '{ForeignOrg:D}', '{ForeignProject:D}', '{ForeignRunId:D}', '{foreignCase:D}', '{foreignVersion:D}', 1);
            """;
    }
}
