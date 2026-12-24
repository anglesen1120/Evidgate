using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Authoring.Domain;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The generated script routes end to end over the real host and PostgreSQL: the context route, register, list and
/// detail, their refusals, the idempotent replay and the one audit row of a real creation.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AuthoringGeneratedScriptIntegrationTests : IClassFixture<TenancyHostPool>
{
    private const string EnvironmentRevision = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Body = "import { expect, test } from '@playwright/test';\n";
    private const string ActionText = "Open the cart";

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public AuthoringGeneratedScriptIntegrationTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org, Guid Project) : IAsyncDisposable
    {
        public Action<HttpRequestHeaders> As => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        public string Scripts => $"/v1/projects/{Project:D}/generated-scripts";

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Context_ReturnsApprovedCaseEnvironmentAndCaps_AndRefusesOtherCasesAndEnvironments()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved");
        var draft = await SeedCaseAsync(world, item, "GRS-002", "draft");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        await SeedEnvironmentAsync(world, "meta", """{"web":"http://169.254.169.254/"}""");

        var ok = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As, new { manual_test_case_id = approved, environment_key = "staging" }, NewKey());
        ok.Status.ShouldBe(HttpStatusCode.OK, ok.ErrorMessage);
        ok.Body.GetProperty("manual_case").GetProperty("steps").GetArrayLength().ShouldBe(2);
        ok.Body.GetProperty("manual_case").GetProperty("steps")[0].GetProperty("action").GetString().ShouldBe(ActionText);
        ok.Body.GetProperty("environment").GetProperty("base_url").GetString().ShouldBe("http://localhost:3000");
        ok.Body.GetProperty("caps").GetProperty("steps").GetInt32().ShouldBe(200);

        await AssertContextRefusalAsync(world, draft, "staging", "/case", "case_not_approved");
        await AssertContextRefusalAsync(world, approved, "prod", "/environment", "environment_missing");
        await AssertContextRefusalAsync(world, approved, "meta", "/environment", "environment_not_approved");
    }

    [Fact]
    public async Task Register_StoresOneRowOneStepSetAndOneAuditWithNoLeak_AndReplaysWith200()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        var body = RegisterBody(world, approved, environmentRevision: EnvironmentRevision, contentOverride: null, hashOverride: null);

        var created = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        created.Body.GetProperty("state").GetString().ShouldBe("draft");
        created.Body.GetProperty("lint_state").GetString().ShouldBe("unavailable");
        created.Body.GetProperty("version").GetInt32().ShouldBe(1);
        var scriptId = created.Id("script_id");

        var replay = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());
        replay.Status.ShouldBe(HttpStatusCode.OK, replay.ErrorMessage);
        replay.Id("script_id").ShouldBe(scriptId);

        (await CountAsync(world, "generated_script", $"id = '{scriptId:D}'")).ShouldBe(1);
        (await CountAsync(world, "generated_script_step", $"script_id = '{scriptId:D}'")).ShouldBe(2);
        (await AuditCountAsync(world, "authoring.script.created", scriptId)).ShouldBe(1);
        var auditText = await AuditMetadataAsync(world, "authoring.script.created", scriptId);
        auditText.ShouldNotContain(ActionText);
        auditText.ShouldNotContain("button");

        var list = await world.Client.SendAsync(HttpMethod.Get, world.Scripts, world.As);
        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        var listJson = list.Body.GetRawText();
        listJson.ShouldNotContain("import { expect");
        listJson.ShouldNotContain("button");
        list.Body.GetProperty("items").EnumerateArray().ShouldContain(row => row.GetProperty("script_id").GetGuid() == scriptId);

        var detail = await world.Client.SendAsync(HttpMethod.Get, world.Scripts + "/" + scriptId.ToString("D"), world.As);
        detail.Status.ShouldBe(HttpStatusCode.OK, detail.ErrorMessage);
        detail.Headers.ETag?.Tag.ShouldBe("\"1\"");
        detail.Body.GetProperty("steps").GetArrayLength().ShouldBe(2);
        detail.Body.GetProperty("steps")[0].GetProperty("locator").GetProperty("strategy").GetString().ShouldBe("role");
        detail.Body.GetRawText().ShouldNotContain("import { expect");
    }

    [Fact]
    public async Task Register_Refusals_LeaveNoScriptRow()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "GRS-001", "approved");
        var draft = await SeedCaseAsync(world, item, "GRS-002", "draft");
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        await AssertRegisterRefusalAsync(
            world, RegisterBody(world, approved, EnvironmentRevision, contentOverride: null, hashOverride: "sha256:" + new string('b', 64)),
            "/content_hash", "hash_mismatch");
        await AssertRegisterRefusalAsync(
            world, RegisterBody(world, approved, EnvironmentRevision, contentOverride: "// evidgate.script: 00000000-0000-8000-8000-000000000000\n" + Body, hashOverride: null),
            "/content", "script_id_mismatch");
        await AssertRegisterRefusalAsync(
            world, RegisterBody(world, approved, "sha256:" + new string('c', 64), contentOverride: null, hashOverride: null),
            "/environment", "environment_not_approved");
        await AssertRegisterRefusalAsync(
            world, RegisterBody(world, draft, EnvironmentRevision, contentOverride: null, hashOverride: null),
            "/case", "case_not_approved");
        await AssertRegisterRefusalAsync(
            world, RegisterBody(world, approved, EnvironmentRevision, contentOverride: null, hashOverride: null, stepCount: 1),
            "/steps", "schema_invalid");
    }

    private static async Task AssertContextRefusalAsync(World world, Guid caseId, string environmentKey, string path, string reason)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post, world.Scripts + "/context", world.As, new { manual_test_case_id = caseId, environment_key = environmentKey }, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(ApiErrorCode.RequestInvalid);
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path && detail.GetProperty("reason").GetString() == reason);
    }

    private async Task AssertRegisterRefusalAsync(World world, object body, string path, string reason)
    {
        var answer = await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, body, NewKey());
        answer.Status.ShouldBe(HttpStatusCode.UnprocessableEntity, answer.ErrorMessage);
        answer.ErrorCode.ShouldBe(ApiErrorCode.RequestInvalid);
        answer.Body.GetProperty("error").GetProperty("details").EnumerateArray().ShouldContain(detail =>
            detail.GetProperty("path").GetString() == path && detail.GetProperty("reason").GetString() == reason);
        (await CountAsync(world, "generated_script", $"project_id = '{world.Project:D}'")).ShouldBe(0);
    }

    private static object RegisterBody(
        World world,
        Guid caseId,
        string environmentRevision,
        string? contentOverride,
        string? hashOverride,
        int? stepCount = null,
        string body = Body,
        object[]? stepsOverride = null,
        int versionNo = 1)
    {
        var scriptId = ScriptId(world, caseId, versionNo, "staging", environmentRevision, body);
        var content = contentOverride ?? "// evidgate.script: " + scriptId.ToString("D") + "\n" + body;
        var hash = hashOverride ?? "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        object[] steps = stepsOverride ??
        [
            new
            {
                no = 1, binding_state = "bound", source = "rules",
                locator = new { strategy = "role", value = "button", name = "Save" },
                pre_action_check = new { exists = true, unique = true, visible = true, enabled = true },
            },
            new { no = 2, binding_state = "unbound", reason = "ambiguous_match", source = "none" },
        ];

        return new
        {
            manual_test_case_id = caseId,
            manual_test_case_version_no = versionNo,
            environment_key = "staging",
            environment_revision_hash = environmentRevision,
            content,
            content_hash = hash,
            lint_state = "passed",
            steps = steps.Take(stepCount ?? steps.Length).ToArray(),
        };
    }

    private static Guid ScriptId(World world, Guid caseId, int versionNo, string environmentKey, string revisionHash, string body) =>
        GeneratedScriptIdentityRules.Derive(
            world.Org, world.Project, caseId, versionNo, environmentKey, revisionHash, "// evidgate.script: x\n" + body).ScriptId;

    internal async Task<World> StartAsync(Action<IServiceCollection>? services = null, string? dedicatedDatabase = null)
    {
        var database = dedicatedDatabase ?? await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.Ci(_fixture.AppConnectionString(database), services: services);
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("scripts"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("scripts"));
        return new World(api, client, database, user, org, project);
    }

    private static async Task<Guid> SeedChecklistItemAsync(World world)
    {
        Guid? parent = null;
        foreach (var kind in new[] { "module", "feature", "category" })
        {
            var created = await world.Client.SendAsync(
                HttpMethod.Post, $"/v1/projects/{world.Project:D}/authoring/nodes", world.As, new { parent_id = parent, kind, title = Unique.Slug(kind) }, NewKey());
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            parent = created.Id("node_id");
        }

        var item = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/authoring/checklist-items", world.As, new { node_id = parent!.Value, title = "Pay online", priority = "high" }, NewKey());
        item.Status.ShouldBe(HttpStatusCode.Created, item.ErrorMessage);
        return item.Id("item_id");
    }

    private async Task<Guid> SeedCaseAsync(
        World world, Guid item, string code, string state, string? stepsJson = null, string title = "Cart case")
    {
        var id = Guid.CreateVersion7();
        var steps = stepsJson
            ?? $$"""{"steps":[{"no":1,"action":"{{ActionText}}","expected":"Shown"},{"no":2,"action":"Click pay","expected":"Paid"}]}""";
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{{id:D}}', '{{world.Org:D}}', '{{world.Project:D}}', '{{item:D}}', '{{code}}', '{{title}}',
                    '{{steps}}'::jsonb,
                    'high', '{{state}}', 'manual')
            """);
        return id;
    }

    internal async Task<Guid> SeedApprovedCaseWithEnvironmentAsync(
        World world, string code = "GRS-001", string title = "Cart case", string? stepsJson = null)
    {
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, code, "approved", stepsJson, title);
        // A world has one staging environment, however many cases it seeds.
        if (await CountAsync(world, "environment", $"project_id = '{world.Project:D}' and environment_key = 'staging'") == 0)
        {
            await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");
        }

        return approved;
    }

    private async Task SeedEnvironmentAsync(World world, string key, string baseUrls)
    {
        var environment = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            insert into public.environment (id, org_id, project_id, environment_key, name)
            values ('{{environment:D}}', '{{world.Org:D}}', '{{world.Project:D}}', '{{key}}', '{{key}}');
            insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by)
            values ('{{revision:D}}', '{{world.Org:D}}', '{{world.Project:D}}', '{{environment:D}}', 1, '{{baseUrls}}'::jsonb, '{}'::jsonb, '{{EnvironmentRevision}}', 'probe');
            update public.environment set current_revision_id = '{{revision:D}}' where id = '{{environment:D}}';
            """);
    }

    internal Task<long> CountAsync(World world, string table, string where) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.{table} where {where}");

    internal Task<long> AuditCountAsync(World world, string action, Guid objectId) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and action = '{action}' and object_id = '{objectId:D}'");

    private Task<string> AuditMetadataAsync(World world, string action, Guid objectId) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"select coalesce(metadata::text, '') from public.audit_log where org_id = '{world.Org:D}' and action = '{action}' and object_id = '{objectId:D}'");
}
