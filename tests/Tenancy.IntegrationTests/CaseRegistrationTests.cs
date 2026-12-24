using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The CI case-registration push through the real host and a migrated PostgreSQL: first registers, rename keeps the
/// case, changed content and member sets append revisions, an identical retry writes nothing, the audit rows, the
/// carried shard/retry/environment settings, the plan read and two parallel pushes.
/// </summary>
[Trait("Category", "Docker")]
public sealed class CaseRegistrationTests(PostgresTenancyFixture fixture)
{
    private const string IdA = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f";
    private const string IdB = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e60";
    private const string IdC = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e61";
    private const string Commit1 = "aaaaaaa1111111";
    private const string Commit2 = "bbbbbbb2222222";

    private readonly PostgresTenancyFixture _fixture = fixture;

    private static JsonElement Cases(ApiAnswer answer) => answer.Body.GetProperty("cases");

    private static JsonElement Suite(ApiAnswer answer) => answer.Body.GetProperty("suites").EnumerateArray().Single();

    private static string[] Scopes => ["case:write", "suite:write"];

    // The CLI test pins that this file is byte for byte what `catalog push` sends for its tree.
    [Fact]
    public async Task Push_TheBodyTheCliSends_IsReadableAsCasesSuiteAndPlan()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var body = await File.ReadAllTextAsync(
            Path.Combine(RepositoryPaths.RepoRoot, "fixtures", "catalog-push", "request.json"), TestContext.Current.CancellationToken);

        var pushed = await world.PushAsync(bearer, null, body);

        pushed.Status.ShouldBe(HttpStatusCode.OK, pushed.ErrorMessage);
        foreach (var entry in Cases(pushed).GetProperty("entries").EnumerateArray())
        {
            var read = await world.Client.SendAsync(HttpMethod.Get, $"/v1/cases/{entry.GetProperty("case_id").GetGuid():D}", world.Admin);
            read.Status.ShouldBe(HttpStatusCode.OK, read.ErrorMessage);
        }

        var revision = Suite(pushed).GetProperty("suite_revision_id").GetGuid();
        (await world.RevisionAsync(revision)).Body.GetProperty("members").GetArrayLength().ShouldBe(2);
        var plan = await world.Client.SendAsync(HttpMethod.Get, $"/v1/suite-revisions/{revision:D}/execution-plan", world.Admin);
        plan.Status.ShouldBe(HttpStatusCode.OK, plan.ErrorMessage);
    }

    [Fact]
    public async Task Push_FirstTime_RegistersCasesAndSuite()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;

        var first = await PushAsync(world, bearer, Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))], [IdA, IdB]);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        Cases(first).GetProperty("registered").GetInt32().ShouldBe(2);
        var suite = Suite(first);
        suite.GetProperty("slug").GetString().ShouldBe("smoke");
        suite.GetProperty("result").GetString().ShouldBe("created");
        suite.GetProperty("revision_no").GetInt32().ShouldBe(1);
        var suiteId = suite.GetProperty("suite_id").GetGuid();
        var revision1 = suite.GetProperty("suite_revision_id").GetGuid();

        var readSuite = await world.SuiteAsync(suiteId);
        readSuite.Id().ShouldBe(suiteId);
        readSuite.Body.GetProperty("head_revision_id").GetGuid().ShouldBe(revision1);
        var readRevision = await world.RevisionAsync(revision1);
        var memberRevisions = readRevision.Body.GetProperty("members").EnumerateArray()
            .Select(member => member.GetProperty("case_revision_id").GetGuid()).ToArray();
        memberRevisions.Length.ShouldBe(2);
        memberRevisions.Distinct().Count().ShouldBe(2);
        readRevision.Body.GetProperty("revision_no").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Push_Rename_KeepsCaseId_AndLeavesTheSuiteRevisionUnchanged()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var first = await PushAsync(world, bearer, Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))], [IdA, IdB]);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var revision1 = Suite(first).GetProperty("suite_revision_id").GetGuid();
        var caseA = await CaseIdAsync(world, IdA);

        var renamed = await PushAsync(world, bearer, Commit2,
            [("moved/a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))], [IdA, IdB]);
        renamed.Status.ShouldBe(HttpStatusCode.OK, renamed.ErrorMessage);
        Cases(renamed).GetProperty("renamed").GetInt32().ShouldBe(1);
        Cases(renamed).GetProperty("unchanged").GetInt32().ShouldBe(1);
        Suite(renamed).GetProperty("result").GetString().ShouldBe("unchanged");
        Suite(renamed).GetProperty("suite_revision_id").GetGuid().ShouldBe(revision1);
        (await CaseIdAsync(world, IdA)).ShouldBe(caseA);
        (await _fixture.ScalarAsync<string>(
            world.Database, $"select file_path from public.test_case where org_id = '{world.Org:D}' and annotation_id = '{IdA}'"))
            .ShouldBe("moved/a.spec.ts");
        (await world.CountAsync("case_rename_history")).ShouldBe(1);
    }

    [Fact]
    public async Task Push_ChangedContent_AppendsOneCaseRevisionAndOneSuiteRevision()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var first = await PushAsync(world, bearer, Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))], [IdA, IdB]);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var revision1 = Suite(first).GetProperty("suite_revision_id").GetGuid();

        var changed = await PushAsync(world, bearer, Commit2,
            [
                ("a.spec.ts", CaseRegistrationWorld.Annotated(IdA, "test('changed', () => { expect(1).toBe(2); });")),
                ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB)),
            ], [IdA, IdB]);
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);
        Cases(changed).GetProperty("revisions").GetInt32().ShouldBe(1);
        // `unchanged` counts case identity; new content shows up in `revisions`.
        Cases(changed).GetProperty("unchanged").GetInt32().ShouldBe(2);
        Suite(changed).GetProperty("result").GetString().ShouldBe("updated");
        Suite(changed).GetProperty("revision_no").GetInt32().ShouldBe(2);
        var revision2 = Suite(changed).GetProperty("suite_revision_id").GetGuid();
        revision2.ShouldNotBe(revision1);
        (await world.CountAsync("test_revision")).ShouldBe(3);
        (await world.RevisionAsync(revision2)).Body.GetProperty("members").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task Push_ChangedMemberSet_AppendsOneSuiteRevision_AndMarksDroppedCaseMissing()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var first = await PushAsync(world, bearer, Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))], [IdA, IdB]);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var revision1 = Suite(first).GetProperty("suite_revision_id").GetGuid();

        var narrowed = await PushAsync(world, bearer, Commit2,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA))], [IdA]);
        narrowed.Status.ShouldBe(HttpStatusCode.OK, narrowed.ErrorMessage);
        Cases(narrowed).GetProperty("missing").GetInt32().ShouldBe(1);
        Suite(narrowed).GetProperty("result").GetString().ShouldBe("updated");
        Suite(narrowed).GetProperty("revision_no").GetInt32().ShouldBe(2);
        var revision2 = Suite(narrowed).GetProperty("suite_revision_id").GetGuid();
        revision2.ShouldNotBe(revision1);
        (await world.RevisionAsync(revision2)).Body.GetProperty("members").GetArrayLength().ShouldBe(1);
    }

    private static Task<ApiAnswer> PushAsync(
        CaseRegistrationWorld world,
        HttpClient bearer,
        string commit,
        (string Path, string Content)[] files,
        string[] memberIds) =>
        world.PushAsync(bearer, null,
            CaseRegistrationWorld.Body(commit, files, CaseRegistrationWorld.Manifest(("smoke", "Smoke", memberIds))));

    private async Task<Guid> CaseIdAsync(CaseRegistrationWorld world, string annotationId) =>
        await _fixture.ScalarAsync<Guid>(
            world.Database, $"select id from public.test_case where org_id = '{world.Org:D}' and annotation_id = '{annotationId}'");

    [Fact]
    public async Task Push_IdenticalTree_WritesNothing_AndKeepsIds()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var body = CaseRegistrationWorld.Body(Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))],
            CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA, IdB])));

        var first = await world.PushAsync(bearer, null, body);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var before = await world.SnapshotAsync();
        var auditBefore = await world.AuditAsync();

        var second = await world.PushAsync(bearer, null, body);

        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        Cases(second).GetProperty("unchanged").GetInt32().ShouldBe(2);
        Cases(second).GetProperty("registered").GetInt32().ShouldBe(0);
        Cases(second).GetProperty("revisions").GetInt32().ShouldBe(0);
        Suite(second).GetProperty("result").GetString().ShouldBe("unchanged");
        Suite(second).GetProperty("suite_id").GetGuid().ShouldBe(Suite(first).GetProperty("suite_id").GetGuid());
        Suite(second).GetProperty("suite_revision_id").GetGuid().ShouldBe(Suite(first).GetProperty("suite_revision_id").GetGuid());
        (await world.SnapshotAsync()).ShouldBe(before);
        (await world.AuditAsync()).ShouldBe(auditBefore);
    }

    [Fact]
    public async Task Push_CarriesHeadRevisionShardRetryEnvironment_AndThePushedRevisionIsPlanReadable()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        using var bearer = (await world.BearerAsync(world.Project, Scopes)).Client;
        var first = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit1,
            [
                ("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)),
                ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB)),
                ("c.spec.ts", CaseRegistrationWorld.Annotated(IdC)),
            ], CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA, IdB]))));
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var suiteId = Suite(first).GetProperty("suite_id").GetGuid();
        var revision1 = (await world.RevisionAsync(Suite(first).GetProperty("suite_revision_id").GetGuid()))
            .Body.GetProperty("members").EnumerateArray().Select(member => member.GetProperty("case_revision_id").GetGuid()).ToList();
        var caseC = await _fixture.ScalarAsync<Guid>(
            world.Database, $"select id from public.test_case where org_id = '{world.Org:D}' and annotation_id = '{IdC}'");
        var revisionC = await _fixture.ScalarAsync<Guid>(
            world.Database, $"select id from public.test_revision where org_id = '{world.Org:D}' and case_id = '{caseC}'");

        var authored = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/suites/{suiteId:D}/revisions", world.Admin,
            new
            {
                members = new[]
                {
                    new { @ref = "a", case_revision_id = revision1[0], @params = (object?)null, required = (bool?)null },
                    new { @ref = "b", case_revision_id = revision1[1], @params = (object?)null, required = (bool?)null },
                    new { @ref = "c", case_revision_id = revisionC, @params = (object?)null, required = (bool?)null },
                },
                shard_strategy = new { kind = "count", count = 2 },
                retry_policy = new { max_retries = 1 },
                environment_requirements = new { data_isolation = "shared" },
            }, RegistryApi.NewKey());
        authored.Status.ShouldBe(HttpStatusCode.Created, authored.ErrorMessage);

        var second = await world.PushAsync(bearer, null, CaseRegistrationWorld.Body(Commit2,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))],
            CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA, IdB]))));
        second.Status.ShouldBe(HttpStatusCode.OK, second.ErrorMessage);
        Suite(second).GetProperty("result").GetString().ShouldBe("updated");
        var pushed = Suite(second).GetProperty("suite_revision_id").GetGuid();
        var read = await world.RevisionAsync(pushed);
        read.Body.GetProperty("shard_strategy").GetProperty("kind").GetString().ShouldBe("count");
        read.Body.GetProperty("shard_strategy").GetProperty("count").GetInt32().ShouldBe(2);
        read.Body.GetProperty("retry_policy").GetProperty("max_retries").GetInt32().ShouldBe(1);
        read.Body.GetProperty("environment_requirements").GetProperty("data_isolation").GetString().ShouldBe("shared");
        read.Body.GetProperty("members").GetArrayLength().ShouldBe(2);

        var planCaller = TenancyApiFactory.Resolved(
            serviceOrg: world.Org, serviceProject: world.Project, servicePermissions: ["suite:plan_read"]);
        var plan = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/suite-revisions/{pushed:D}/execution-plan", planCaller);
        plan.Status.ShouldBe(HttpStatusCode.OK, plan.ErrorMessage);
        plan.Body.GetProperty("members").GetArrayLength().ShouldBe(2);
    }

    [Fact]
    public async Task Push_Changed_AuditsThreeRows_UnchangedSuppresses()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        var (token, tokenId) = await world.BearerTokenAsync(world.Project, Scopes);
        var caller = CaseRegistrationWorld.WithBearer(token);
        var before = (await world.AuditAsync()).Count;

        var changed = await world.PushAsync(world.Client, caller, CaseRegistrationWorld.Body(Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA))], CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA]))));
        changed.Status.ShouldBe(HttpStatusCode.OK, changed.ErrorMessage);
        var suiteId = Suite(changed).GetProperty("suite_id").GetGuid();
        var revisionId = Suite(changed).GetProperty("suite_revision_id").GetGuid();

        var audit = await world.AuditAsync();
        audit.Count.ShouldBe(before + 3);
        audit.ShouldContain($"catalog.case_registration|project|{world.Project:D}|{world.Project:D}|ci_producer");
        audit.ShouldContain($"suite.create|suite|{suiteId:D}|{world.Project:D}|ci_producer");
        audit.ShouldContain($"suite_revision.create|suite_revision|{revisionId:D}|{world.Project:D}|ci_producer");
        (await _fixture.ScalarAsync<string>(
            world.Database,
            $"select actor_id from public.audit_log where org_id = '{world.Org:D}' and action = 'suite.create' order by seq desc limit 1"))
            .ShouldBe(tokenId.ToString("D"));

        var unchanged = await world.PushAsync(world.Client, caller, CaseRegistrationWorld.Body(Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA))], CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA]))));
        unchanged.Status.ShouldBe(HttpStatusCode.OK, unchanged.ErrorMessage);
        Suite(unchanged).GetProperty("result").GetString().ShouldBe("unchanged");
        (await world.AuditAsync()).ShouldBe(audit);
    }

    [Fact]
    public async Task Push_TwoParallel_Each200Or503_AndNoDuplicateRows()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        var (token, _) = await world.BearerTokenAsync(world.Project, Scopes);
        var caller = CaseRegistrationWorld.WithBearer(token);
        var body = CaseRegistrationWorld.Body(Commit1,
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))],
            CaseRegistrationWorld.Manifest(("smoke", "Smoke", [IdA, IdB])));

        var answers = await Task.WhenAll(
            Task.Run(() => world.PushAsync(world.Client, caller, body)),
            Task.Run(() => world.PushAsync(world.Client, caller, body)));

        foreach (var answer in answers)
        {
            answer.Status.ShouldBeOneOf(HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable);
            if (answer.Status == HttpStatusCode.ServiceUnavailable)
            {
                answer.ErrorCode.ShouldBe("unavailable");
            }
        }

        (await world.CountAsync("test_case")).ShouldBe(2);
        (await world.CountAsync("test_revision")).ShouldBe(2);
        (await world.CountAsync("suite")).ShouldBe(1);
        (await world.CountAsync("suite_revision")).ShouldBe(1);
        (await world.CountAsync("suite_member")).ShouldBe(2);
    }
}
