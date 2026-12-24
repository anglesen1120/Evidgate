using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Authoring.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The project testability route and the snapshot a script registration writes, end to end over the real host and
/// PostgreSQL: the score table, the never-measured answer, the contract shape, the token refusal and the lock order
/// of two parallel registrations.
/// </summary>
[Trait("Category", "Docker")]
public sealed partial class AuthoringTestabilityIntegrationTests : IClassFixture<TenancyHostPool>
{
    private const string EnvironmentRevision = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Body = "import { expect, test } from '@playwright/test';\n";

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public AuthoringTestabilityIntegrationTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed record World(TenancyApiFactory Api, HttpClient Client, string Database, Guid User, Guid Org, Guid Project) : IAsyncDisposable
    {
        public Action<HttpRequestHeaders> As => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        public string Scripts => $"/v1/projects/{Project:D}/generated-scripts";

        public string Testability => $"/v1/projects/{Project:D}/testability";

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Api.DisposeAsync();
        }
    }

    [Fact]
    public async Task Register_AllBoundScript_Scores100()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var approved = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        var created = await RegisterScriptAsync(world, approved, 1, bound: 2, unbound: 0, notApplicable: 0);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").GetInt32().ShouldBe(100);
        answer.Body.GetProperty("formula_version").GetInt32().ShouldBe(TestabilityFormula.FormulaVersion);
        ShouldCounts(answer, bound: 2, notApplicable: 0, unbound: 0, cases: 1, casesWithoutElementSteps: 0);
        answer.Body.GetProperty("measured_at").GetDateTimeOffset().ShouldBeGreaterThan(DateTimeOffset.MinValue);
        answer.Body.TryGetProperty("unavailable_reason", out _).ShouldBeFalse("a scored measurement carries no reason");
    }

    [Fact]
    public async Task Register_MixedCases_ExcludesNotApplicableOnlyOldVersionAndKeepsNewestScript()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        // A: two scripts of the same case version; the newest (2 bound) wins over the older (1 bound, 1 unbound).
        var caseA = await SeedCaseAsync(world, item, "TST-001", 2);
        (await RegisterScriptAsync(world, caseA, 1, bound: 1, unbound: 1, notApplicable: 0, tag: "a-old"))
            .Status.ShouldBe(HttpStatusCode.Created);
        (await RegisterScriptAsync(world, caseA, 1, bound: 2, unbound: 0, notApplicable: 0, tag: "a-new"))
            .Status.ShouldBe(HttpStatusCode.Created);

        // B: 1 bound of 2 steps -> 1/2.
        var caseB = await SeedCaseAsync(world, item, "TST-002", 2);
        (await RegisterScriptAsync(world, caseB, 1, bound: 1, unbound: 1, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        // C: registered at version 1, then the case moves to version 2; the old-version script is ignored.
        var caseC = await SeedCaseAsync(world, item, "TST-003", 2);
        (await RegisterScriptAsync(world, caseC, 1, bound: 0, unbound: 1, notApplicable: 1))
            .Status.ShouldBe(HttpStatusCode.Created);
        await BumpCaseVersionAsync(world, caseC);

        // D: only not-applicable steps -> excluded from the mean, counted in cases_without_element_steps.
        var caseD = await SeedCaseAsync(world, item, "TST-004", 2);
        (await RegisterScriptAsync(world, caseD, 1, bound: 0, unbound: 0, notApplicable: 2))
            .Status.ShouldBe(HttpStatusCode.Created);

        // E: 1 bound of 3 steps -> 1/3.
        var caseE = await SeedCaseAsync(world, item, "TST-005", 3);
        (await RegisterScriptAsync(world, caseE, 1, bound: 1, unbound: 2, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        // Mean over A (1), B (1/2), E (1/3): (6/6 + 3/6 + 2/6) / 3 = 11/18 = 61.111% -> 61.
        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").GetInt32().ShouldBe(61);
        ShouldCounts(answer, bound: 4, notApplicable: 2, unbound: 3, cases: 3, casesWithoutElementSteps: 1);
    }

    [Fact]
    public async Task Register_MeanOnAHalfPercent_RoundsHalfUp()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        // 1/8 (1 bound of 8) and 1/200 (1 bound of 200): mean = (1/8 + 1/200) / 2 = 13/200 = 6.5% -> 7.
        // Round-half-even and truncation both answer 6.
        var eighth = await SeedCaseAsync(world, item, "TST-001", 8);
        (await RegisterScriptAsync(world, eighth, 1, bound: 1, unbound: 7, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);
        var twoHundredth = await SeedCaseAsync(world, item, "TST-002", 200);
        (await RegisterScriptAsync(world, twoHundredth, 1, bound: 1, unbound: 199, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").GetInt32().ShouldBe(7);
    }

    [Fact]
    public async Task Register_NonTerminatingRatios_ScoresFromTheExactMean()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        // 2/3 and 1/8: exact mean (16/24 + 3/24) / 2 = 19/48 = 39.5833% -> 40; truncating each ratio to two
        // decimals gives (0.66 + 0.12) / 2 = 39%.
        var twoThirds = await SeedCaseAsync(world, item, "TST-001", 3);
        (await RegisterScriptAsync(world, twoThirds, 1, bound: 2, unbound: 1, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);
        var eighth = await SeedCaseAsync(world, item, "TST-002", 8);
        (await RegisterScriptAsync(world, eighth, 1, bound: 1, unbound: 7, notApplicable: 0))
            .Status.ShouldBe(HttpStatusCode.Created);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").GetInt32().ShouldBe(40);
        ShouldCounts(answer, bound: 3, notApplicable: 0, unbound: 8, cases: 2, casesWithoutElementSteps: 0);
    }

    [Fact]
    public async Task Register_NotApplicableOnlyScript_MeasuresNullWithNoEvidence()
    {
        await using var world = await StartAsync();
        var item = await SeedChecklistItemAsync(world);
        var only = await SeedCaseAsync(world, item, "TST-001", 2);
        await SeedEnvironmentAsync(world, "staging", """{"web":"http://localhost:3000"}""");

        (await RegisterScriptAsync(world, only, 1, bound: 0, unbound: 0, notApplicable: 2))
            .Status.ShouldBe(HttpStatusCode.Created);

        var answer = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        answer.Body.GetProperty("score").ValueKind.ShouldBe(System.Text.Json.JsonValueKind.Null, "never 0");
        answer.Body.GetProperty("unavailable_reason").GetString().ShouldBe("no_evidence");
        answer.Body.TryGetProperty("measured_at", out _).ShouldBeTrue("a measurement did run");
        ShouldCounts(answer, bound: 0, notApplicable: 2, unbound: 0, cases: 0, casesWithoutElementSteps: 1);
    }

    [Fact]
    public async Task Testability_OtherOrgProjectOrUnknownProject_Is404()
    {
        await using var world = await StartAsync();
        await using var foreign = await StartAsync();
        var unknown = Guid.CreateVersion7();

        var foreignProject = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{foreign.Project:D}/testability", world.As);
        var unknownProject = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/projects/{unknown:D}/testability", world.As);
        foreignProject.Status.ShouldBe(HttpStatusCode.NotFound);
        unknownProject.Status.ShouldBe(HttpStatusCode.NotFound);
        ErrorShape(foreignProject).ShouldBe(ErrorShape(unknownProject));
    }

    [Fact]
    public async Task Testability_ApiToken_IsRefusedWhileTheMemberReads()
    {
        await using var world = await StartAsync();
        var token = await CreateTokenAsync(world, ["authoring:read"]);

        var refused = await world.Client.SendAsync(HttpMethod.Get, world.Testability, Bearer(token.Value));
        refused.Status.ShouldBe(HttpStatusCode.Forbidden);
        refused.ErrorCode.ShouldBe("permission_denied");

        // Positive controls: the member reads the same route, and the token reads an open GET route.
        var member = await world.Client.SendAsync(HttpMethod.Get, world.Testability, world.As);
        member.Status.ShouldBe(HttpStatusCode.OK, member.ErrorMessage);
        var open = await world.Client.SendAsync(HttpMethod.Get, world.Scripts, Bearer(token.Value));
        open.Status.ShouldBe(HttpStatusCode.OK, open.ErrorMessage);
    }

    // ------------------------------------------------------------------ world and request helpers

    private async Task<World> StartAsync()
    {
        var database = await _fixture.SharedDatabaseAsync();
        var api = TenancyApiFactory.Ci(_fixture.AppConnectionString(database));
        var client = api.CreateClient();
        var user = Guid.CreateVersion7();
        var org = await CreateOrgAsync(client, user, Unique.Slug("testability"));
        var project = await CreateProjectAsync(client, user, org, Unique.Slug("testability"));
        return new World(api, client, database, user, org, project);
    }

    private static async Task<Guid> SeedChecklistItemAsync(World world)
    {
        Guid? parent = null;
        foreach (var kind in new[] { "module", "feature", "category" })
        {
            var created = await world.Client.SendAsync(
                HttpMethod.Post, $"/v1/projects/{world.Project:D}/authoring/nodes", world.As,
                new { parent_id = parent, kind, title = Unique.Slug(kind) }, NewKey());
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            parent = created.Id("node_id");
        }

        var item = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{world.Project:D}/authoring/checklist-items", world.As,
            new { node_id = parent!.Value, title = "Pay online", priority = "high" }, NewKey());
        item.Status.ShouldBe(HttpStatusCode.Created, item.ErrorMessage);
        return item.Id("item_id");
    }

    private async Task<Guid> SeedCaseAsync(World world, Guid item, string code, int stepCount)
    {
        var id = Guid.CreateVersion7();
        var steps = string.Join(",", Enumerable.Range(1, stepCount)
            .Select(no => $$"""{"no":{{no}},"action":"Act {{no}}","expected":"Result {{no}}"}"""));
        var stepsJson = $$"""{"steps":[{{steps}}]}""";
        await _fixture.ExecuteAsync(
            world.Database,
            $$"""
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{{id:D}}', '{{world.Org:D}}', '{{world.Project:D}}', '{{item:D}}', '{{code}}', 'Case {{code}}',
                    '{{stepsJson}}'::jsonb, 'high', 'approved', 'manual')
            """);
        return id;
    }

    private Task BumpCaseVersionAsync(World world, Guid caseId) =>
        _fixture.ExecuteAsync(
            world.Database,
            $"update public.manual_test_case set title = title || ' v2' where id = '{caseId:D}'");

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

    private static async Task<ApiAnswer> RegisterScriptAsync(
        World world,
        Guid caseId,
        int versionNo,
        int bound,
        int unbound,
        int notApplicable,
        string? tag = null)
    {
        var body = $"{Body}// {(tag ?? Guid.NewGuid().ToString("N", System.Globalization.CultureInfo.InvariantCulture))}\n";
        var scriptId = GeneratedScriptIdentityRules.Derive(
            world.Org, world.Project, caseId, versionNo, "staging", EnvironmentRevision,
            "// evidgate.script: x\n" + body).ScriptId;
        var content = "// evidgate.script: " + scriptId.ToString("D") + "\n" + body;
        var hash = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        var steps = BuildSteps(bound, unbound, notApplicable);
        var request = new
        {
            manual_test_case_id = caseId,
            manual_test_case_version_no = versionNo,
            environment_key = "staging",
            environment_revision_hash = EnvironmentRevision,
            content,
            content_hash = hash,
            lint_state = "passed",
            steps,
        };
        return await world.Client.SendAsync(HttpMethod.Post, world.Scripts, world.As, request, NewKey());
    }

    private static object[] BuildSteps(int bound, int unbound, int notApplicable)
    {
        var steps = new List<object>(bound + unbound + notApplicable);
        for (var i = 0; i < bound; i++)
        {
            steps.Add(new
            {
                no = steps.Count + 1,
                binding_state = "bound",
                source = "rules",
                locator = new { strategy = "role", value = "button", name = "Save" },
                pre_action_check = new { exists = true, unique = true, visible = true, enabled = true },
            });
        }

        for (var i = 0; i < unbound; i++)
        {
            steps.Add(new { no = steps.Count + 1, binding_state = "unbound", reason = "ambiguous_match", source = "none" });
        }

        for (var i = 0; i < notApplicable; i++)
        {
            steps.Add(new { no = steps.Count + 1, binding_state = "not_applicable", reason = "navigation_only", source = "none" });
        }

        return [.. steps];
    }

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

    private static void ShouldCounts(
        ApiAnswer answer, long bound, long notApplicable, long unbound, long cases, long casesWithoutElementSteps)
    {
        var counts = answer.Body.GetProperty("evidence_counts");
        counts.GetProperty("bound").GetInt64().ShouldBe(bound);
        counts.GetProperty("not_applicable").GetInt64().ShouldBe(notApplicable);
        counts.GetProperty("unbound").GetInt64().ShouldBe(unbound);
        counts.GetProperty("cases").GetInt64().ShouldBe(cases);
        counts.GetProperty("cases_without_element_steps").GetInt64().ShouldBe(casesWithoutElementSteps);
    }

    private Task<long> SnapshotCountAsync(World world) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.project_testability_snapshot where project_id = '{world.Project:D}'");

    private Task<long> CountAsync(World world, string table, string where) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.{table} where {where}");

    private static Action<HttpRequestHeaders> Bearer(string token) =>
        headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private sealed record CreatedToken(Guid Id, string Value);

    private static async Task<CreatedToken> CreateTokenAsync(World world, string[] permissions)
    {
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{world.Project:D}/api-tokens",
            world.As,
            new { name = "testability-read", permissions, expires_at = DateTimeOffset.UtcNow.AddDays(2) },
            NewKey());
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        return new CreatedToken(answer.Id(), answer.Text("token")!);
    }
}
