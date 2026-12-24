using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The quoted jsonb literals the seeds share; a raw interpolated string cannot spell them inline.</summary>
internal static class ManualRunJson
{
    internal const string OneStep = """'{"steps":[{"no":1,"action":"Open","expected":"Shown"}]}'""";
    internal const string NoSteps = """'{"steps":[]}'""";
    internal const string StagingUrls = """'{"web":"https://staging.example.test"}'""";
    internal const string Dependencies = """'{"postgres":"18.0"}'""";
    internal const string SiblingUrls = """'{"web":"https://sibling.example.test"}'""";
    internal const string ForeignUrls = """'{"web":"https://foreign.example.test"}'""";
}

/// <summary>
/// One tenant world of the manual run suites: a real-resolver host, the project and its sibling project, a foreign
/// organization, the tree and the ids a refusal must not resolve. The owner seeds the structure; the admin member
/// created here writes cases and runs through the real routes.
/// </summary>
internal sealed class ManualRunWorld : IAsyncDisposable
{
    private readonly PostgresTenancyFixture _fixture;

    private ManualRunWorld(
        PostgresTenancyFixture fixture,
        TenancyApiFactory api,
        HttpClient client,
        string database,
        Seeded ids,
        Guid admin)
    {
        _fixture = fixture;
        Api = api;
        Client = client;
        Database = database;
        _ids = ids;
        Admin = admin;
    }

    private readonly Seeded _ids;

    internal TenancyApiFactory Api { get; }

    internal HttpClient Client { get; }

    internal string Database { get; }

    internal Guid Org => _ids.Org;

    internal Guid Project => _ids.Project;

    internal Guid SiblingProject => _ids.SiblingProject;

    internal Guid ForeignOrg => _ids.ForeignOrg;

    internal Guid ForeignProject => _ids.ForeignProject;

    internal Guid Node => _ids.Node;

    internal Guid ChildNode => _ids.ChildNode;

    internal Guid Item => _ids.Item;

    internal Guid OtherItem => _ids.OtherItem;

    internal Guid Requirement => _ids.Requirement;

    internal Guid EnvironmentRevision => _ids.EnvironmentRevision;

    internal Guid ActiveRelease => _ids.ActiveRelease;

    internal Guid DraftRelease => _ids.DraftRelease;

    internal Guid SiblingNode => _ids.SiblingNode;

    internal Guid SiblingCase => _ids.SiblingCase;

    internal Guid SiblingRequirement => _ids.SiblingRequirement;

    internal Guid SiblingEnvironmentRevision => _ids.SiblingEnvironmentRevision;

    internal Guid SiblingRelease => _ids.SiblingRelease;

    internal Guid ForeignNode => _ids.ForeignNode;

    internal Guid ForeignCase => _ids.ForeignCase;

    internal Guid ForeignRequirement => _ids.ForeignRequirement;

    internal Guid ForeignEnvironmentRevision => _ids.ForeignEnvironmentRevision;

    internal Guid ForeignRelease => _ids.ForeignRelease;

    internal Guid Admin { get; }

    internal string RunsPath => $"/v1/projects/{Project:D}/manual-runs";

    internal Action<HttpRequestHeaders> As(Guid user) => TenancyApiFactory.Resolved(user: user, orgHeader: Org);

    internal static string RunPath(Guid runId) => string.Create(CultureInfo.InvariantCulture, $"/v1/manual-runs/{runId:D}");

    internal static async Task<ManualRunWorld> StartAsync(
        PostgresTenancyFixture fixture,
        TenancyHostPool hosts,
        Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? services = null,
        IReadOnlyDictionary<string, string?>? configuration = null)
    {
        var database = await fixture.SharedDatabaseAsync();
        var api = hosts.RealResolver(database, configuration, services);
        var client = api.CreateClient();
        var ids = Seeded.Create();
        await fixture.ExecuteAsync(database, ids.Sql(Unique.Slug("run")));
        var admin = await RegistryApi.AddMemberAsync(fixture, database, ids.Org, "tenant_admin");
        return new ManualRunWorld(fixture, api, client, database, ids, admin);
    }

    internal Task ExecuteAsync(string sql) => _fixture.ExecuteAsync(Database, sql);

    internal Task<T> ScalarAsync<T>(string sql) => _fixture.ScalarAsync<T>(Database, sql);

    internal Task<long> CountRunsAsync() => ScalarAsync<long>(
        $"select count(*) from public.manual_run where org_id = '{Org:D}' and project_id = '{Project:D}'");

    /// <summary>Creates one manual case through the routes as the admin; <paramref name="state"/> is draft, approved or retired.</summary>
    internal async Task<Guid> CreateCaseAsync(Guid item, string title, string state = "approved")
    {
        var basePath = string.Create(CultureInfo.InvariantCulture, $"/v1/projects/{Project:D}/authoring/manual-cases");
        var created = await Client.SendAsync(
            HttpMethod.Post,
            basePath,
            As(Admin),
            new
            {
                checklist_item_id = item,
                title,
                steps = new[] { new { no = 1, action = "Open the screen", expected = "It shows" } },
                priority = "high",
            },
            NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var caseId = created.Id("case_id");
        if (string.Equals(state, "draft", StringComparison.Ordinal))
        {
            return caseId;
        }

        var statePath = basePath + "/" + caseId.ToString("D") + "/state";
        var version = await MoveAsync(statePath, "approved", "\"" + created.Body.GetProperty("version").GetInt32().ToString(CultureInfo.InvariantCulture) + "\"");
        if (string.Equals(state, "retired", StringComparison.Ordinal))
        {
            await MoveAsync(statePath, "retired", "\"" + version.ToString(CultureInfo.InvariantCulture) + "\"");
        }

        return caseId;
    }

    internal Task<ApiAnswer> CloseRunAsync(Guid runId, Guid? user = null, string? key = null) =>
        Client.SendAsync(HttpMethod.Post, RunPath(runId) + "/close", As(user ?? Admin), idempotencyKey: key ?? NewKey());

    internal Task<ApiAnswer> CreateRunAsync(object body, Guid? user = null, string? key = null) =>
        Client.SendAsync(HttpMethod.Post, RunsPath, As(user ?? Admin), body, key ?? NewKey());

    internal Task<ApiAnswer> CreateRunRawAsync(string json, Guid? user = null, string? key = null) =>
        Client.SendRawAsync(HttpMethod.Post, RunsPath, As(user ?? Admin), json, key ?? NewKey());

    internal Task<ApiAnswer> ListRunsAsync(string? query = null, Guid? user = null) =>
        Client.SendAsync(HttpMethod.Get, RunsPath + query, As(user ?? Admin));

    internal Task<ApiAnswer> GetRunAsync(Guid runId, string? query = null, Guid? user = null) =>
        Client.SendAsync(HttpMethod.Get, RunPath(runId) + query, As(user ?? Admin));

    internal Task<Guid> AddMemberAsync(string? roleCode) =>
        RegistryApi.AddMemberAsync(_fixture, Database, Org, roleCode);

    /// <summary>A run with one pinned case written past the routes, for a project the caller has no way to create one in.</summary>
    internal async Task<(Guid RunId, Guid RunCaseId)> SeedRunAsync(Guid org, Guid project, Guid caseId)
    {
        var (runId, runCaseId) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await ExecuteAsync($"""
            insert into public.manual_run (id, org_id, project_id, name, build_label)
            values ('{runId:D}', '{org:D}', '{project:D}', 'Seeded run', 'seed');
            insert into public.manual_run_case (id, org_id, project_id, manual_run_id, manual_test_case_id, authoring_version_id, position)
            select '{runCaseId:D}', v.org_id, v.project_id, '{runId:D}', v.entity_id, v.id, 1
              from public.authoring_version v
             where v.org_id = '{org:D}' and v.entity_id = '{caseId:D}';
            """);
        return (runId, runCaseId);
    }

    /// <summary>Seeds <paramref name="count"/> approved cases under one item, each with one version, coded <c>PREFIX-001..</c>.</summary>
    internal async Task<Guid[]> SeedBulkCasesAsync(Guid item, string codePrefix, int count)
    {
        var ids = Enumerable.Range(0, count).Select(_ => Guid.CreateVersion7()).ToArray();
        var array = string.Join(",", ids.Select(id => $"'{id:D}'::uuid"));
        await ExecuteAsync($"""
            insert into public.manual_test_case
                (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            select c.id, '{Org:D}', '{Project:D}', '{item:D}',
                   '{codePrefix}-' || lpad(c.ord::text, 3, '0'), 'Bulk case ' || c.ord,
                   {ManualRunJson.OneStep}::jsonb, 'high', 'approved', 'manual'
              from unnest(array[{array}]::uuid[]) with ordinality as c(id, ord);

            insert into public.authoring_version
                (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source)
            select gen_random_uuid(), '{Org:D}', '{Project:D}', 'manual_test_case', c.id, 1, gen_random_uuid(), 'create',
                   jsonb_build_object('title', c.title, 'steps', c.steps), 'sha256:' || repeat('e', 64), 'manual'
              from public.manual_test_case c
             where c.org_id = '{Org:D}' and c.project_id = '{Project:D}' and c.code like '{codePrefix}-%';
            """);
        return ids;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Api.DisposeAsync();
    }

    private async Task<int> MoveAsync(string statePath, string state, string ifMatch)
    {
        // Retiring is the one move that needs a reason.
        object body = string.Equals(state, "retired", StringComparison.Ordinal) ? new { state, reason = "no longer run" } : new { state };
        var moved = await Client.SendAsync(HttpMethod.Post, statePath, As(Admin), body, NewKey(), ifMatch);
        moved.Status.ShouldBe(HttpStatusCode.OK, moved.ErrorMessage);
        return moved.Body.GetProperty("version").GetInt32();
    }

    private sealed record Seeded(
        Guid Org,
        Guid Project,
        Guid SiblingProject,
        Guid ForeignOrg,
        Guid ForeignProject,
        Guid Node,
        Guid ChildNode,
        Guid Item,
        Guid OtherItem,
        Guid Requirement,
        Guid EnvironmentRevision,
        Guid ActiveRelease,
        Guid DraftRelease,
        Guid SiblingNode,
        Guid SiblingCase,
        Guid SiblingRequirement,
        Guid SiblingEnvironmentRevision,
        Guid SiblingRelease,
        Guid ForeignNode,
        Guid ForeignCase,
        Guid ForeignRequirement,
        Guid ForeignEnvironmentRevision,
        Guid ForeignRelease)
    {
        private const string Hash = "'sha256:' || repeat('a', 64)";

        internal static Seeded Create() => new(
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());

        internal string Sql(string slug)
        {
            var environment = Guid.CreateVersion7();
            var siblingEnvironment = Guid.CreateVersion7();
            var foreignEnvironment = Guid.CreateVersion7();
            var siblingItem = Guid.CreateVersion7();
            var foreignItem = Guid.CreateVersion7();

            return $"""
                insert into public.organization (id, name, slug) values
                  ('{Org}', 'Manual runs org', '{slug}-org'),
                  ('{ForeignOrg}', 'Foreign org', '{slug}-foreign');
                insert into public.project (id, org_id, name, slug) values
                  ('{Project}', '{Org}', 'Manual runs project', '{slug}-project'),
                  ('{SiblingProject}', '{Org}', 'Sibling project', '{slug}-sibling'),
                  ('{ForeignProject}', '{ForeignOrg}', 'Foreign project', '{slug}-foreign-project');
                insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position) values
                  ('{Node}', '{Org}', '{Project}', null, 'module', 'Checkout', 0),
                  ('{ChildNode}', '{Org}', '{Project}', '{Node}', 'feature', 'Payment', 0),
                  ('{SiblingNode}', '{Org}', '{SiblingProject}', null, 'module', 'Sibling', 0),
                  ('{ForeignNode}', '{ForeignOrg}', '{ForeignProject}', null, 'module', 'Foreign', 0);
                insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position) values
                  ('{Item}', '{Org}', '{Project}', '{ChildNode}', 'Pay by card', 'high', 'active', 'manual', 0),
                  ('{OtherItem}', '{Org}', '{Project}', '{Node}', 'Order summary', 'low', 'active', 'manual', 1),
                  ('{siblingItem}', '{Org}', '{SiblingProject}', '{SiblingNode}', 'Sibling item', 'high', 'active', 'manual', 0),
                  ('{foreignItem}', '{ForeignOrg}', '{ForeignProject}', '{ForeignNode}', 'Foreign item', 'high', 'active', 'manual', 0);
                insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source) values
                  ('{SiblingCase}', '{Org}', '{SiblingProject}', '{siblingItem}', 'SIB-001', 'Sibling case', {ManualRunJson.NoSteps}::jsonb, 'high', 'approved', 'manual'),
                  ('{ForeignCase}', '{ForeignOrg}', '{ForeignProject}', '{foreignItem}', 'FOR-001', 'Foreign case', {ManualRunJson.NoSteps}::jsonb, 'high', 'approved', 'manual');
                insert into public.authoring_version (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source)
                select gen_random_uuid(), org_id, project_id, 'manual_test_case', id, 1, gen_random_uuid(), 'create',
                       jsonb_build_object('title', title), {Hash}, 'manual'
                  from public.manual_test_case
                 where id in ('{SiblingCase}', '{ForeignCase}');
                insert into public.requirement (id, org_id, project_id, kind, title, head_version_no) values
                  ('{Requirement}', '{Org}', '{Project}', 'user_story', 'Pay with a saved card', 1),
                  ('{SiblingRequirement}', '{Org}', '{SiblingProject}', 'user_story', 'Sibling story', 1),
                  ('{ForeignRequirement}', '{ForeignOrg}', '{ForeignProject}', 'user_story', 'Foreign story', 1);
                insert into public.requirement_version (id, org_id, project_id, requirement_id, version_no, body, content_hash, source) values
                  ('{Guid.CreateVersion7()}', '{Org}', '{Project}', '{Requirement}', 1, 'The buyer pays with a saved card.', {Hash}, 'manual'),
                  ('{Guid.CreateVersion7()}', '{Org}', '{SiblingProject}', '{SiblingRequirement}', 1, 'The sibling payer pays.', {Hash}, 'manual'),
                  ('{Guid.CreateVersion7()}', '{ForeignOrg}', '{ForeignProject}', '{ForeignRequirement}', 1, 'The foreign payer pays.', {Hash}, 'manual');
                insert into public.environment (id, org_id, project_id, environment_key, name) values
                  ('{environment}', '{Org}', '{Project}', 'staging', 'Staging'),
                  ('{siblingEnvironment}', '{Org}', '{SiblingProject}', 'staging', 'Sibling staging'),
                  ('{foreignEnvironment}', '{ForeignOrg}', '{ForeignProject}', 'staging', 'Foreign staging');
                insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by) values
                  ('{EnvironmentRevision}', '{Org}', '{Project}', '{environment}', 1, {ManualRunJson.StagingUrls}, {ManualRunJson.Dependencies}, 'sha256:' || repeat('a', 64), 'seed'),
                  ('{SiblingEnvironmentRevision}', '{Org}', '{SiblingProject}', '{siblingEnvironment}', 1, {ManualRunJson.SiblingUrls}, {ManualRunJson.Dependencies}, 'sha256:' || repeat('b', 64), 'seed'),
                  ('{ForeignEnvironmentRevision}', '{ForeignOrg}', '{ForeignProject}', '{foreignEnvironment}', 1, {ManualRunJson.ForeignUrls}, {ManualRunJson.Dependencies}, 'sha256:' || repeat('c', 64), 'seed');
                insert into public.release (id, org_id, project_id, name, created_by) values
                  ('{ActiveRelease}', '{Org}', '{Project}', 'v1.0.0', 'seed'),
                  ('{DraftRelease}', '{Org}', '{Project}', 'v1.1.0', 'seed'),
                  ('{SiblingRelease}', '{Org}', '{SiblingProject}', 'v2.0.0', 'seed'),
                  ('{ForeignRelease}', '{ForeignOrg}', '{ForeignProject}', 'v9.0.0', 'seed');
                insert into public.release_component (id, org_id, release_id, component_key, digest, environment_revision_id) values
                  ('{Guid.CreateVersion7()}', '{Org}', '{ActiveRelease}', 'api', 'sha256:' || repeat('1', 64), '{EnvironmentRevision}'),
                  ('{Guid.CreateVersion7()}', '{Org}', '{SiblingRelease}', 'api', 'sha256:' || repeat('2', 64), '{SiblingEnvironmentRevision}'),
                  ('{Guid.CreateVersion7()}', '{ForeignOrg}', '{ForeignRelease}', 'api', 'sha256:' || repeat('3', 64), '{ForeignEnvironmentRevision}');
                update public.release set state = 'active' where id in ('{ActiveRelease}', '{SiblingRelease}', '{ForeignRelease}');
                """;
        }
    }
}
