using System.Net;
using System.Net.Http.Headers;
using Evidgate.Modules.Orchestrator.Domain;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A copied test tree carries the same <c>evidgate.id</c>s everywhere it is pushed. Each project — a sibling in one
/// org, or another org — registers its own cases through <c>catalog push</c>'s route, plans and accepts results under
/// the same <c>execution_key</c>, and no answer of one carries another's case ids.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SharedFileIdTests(PostgresTenancyFixture fixture)
{
    private const string IdA = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e5f";
    private const string IdB = "018f2f0e-8a52-7c4b-9d3e-5a1b2c3d4e60";

    private readonly PostgresTenancyFixture _fixture = fixture;

    private static readonly string[] FileIds = [IdA, IdB];

    private sealed record Target(Guid Org, Guid Project, Action<HttpRequestHeaders> Caller);

    private sealed record Pushed(Target Target, Guid SuiteRevision, Guid[] CaseIds);

    [Fact]
    public async Task SameFileIds_InTwoProjectsAndTwoOrgs_KeepTheirOwnCases_AndAcceptTheSameKeys()
    {
        await using var world = await CaseRegistrationWorld.StartAsync(_fixture);
        var other = await world.NewTenantAsync();
        Target[] targets =
        [
            new(world.Org, world.Project, world.Admin),
            new(world.Org, world.Sibling, world.Admin),
            new(other.Org, other.Project, TenancyApiFactory.Resolved(user: other.User, orgHeader: other.Org)),
        ];

        var pushed = new List<Pushed>();
        foreach (var target in targets)
        {
            pushed.Add(await PushAsync(world, target));
        }

        pushed.SelectMany(push => push.CaseIds).Distinct().Count().ShouldBe(6, "each project has its own cases");
        var keys = new List<string[]>();
        foreach (var push in pushed)
        {
            keys.Add(await RunAndReportAsync(world, push));
            await AssertReadsOnlyOwnCasesAsync(world, push);
        }

        keys[1].ShouldBe(keys[0], "a sibling project computes the same keys from the same file ids");
        keys[2].ShouldBe(keys[0], "so does another org");
        foreach (var caseId in pushed[0].CaseIds)
        {
            var path = $"/v1/cases/{caseId:D}";
            (await world.Client.SendAsync(HttpMethod.Get, path, targets[0].Caller)).Status.ShouldBe(HttpStatusCode.OK);
            (await world.Client.SendAsync(HttpMethod.Get, path, targets[2].Caller)).Status.ShouldBe(HttpStatusCode.NotFound);
        }
    }

    /// <summary>The <c>catalog push</c> of the same two annotated files into one project, with an ingest token of it.</summary>
    private static async Task<Pushed> PushAsync(CaseRegistrationWorld world, Target target)
    {
        var (secret, _) = await world.MintAsync(target.Project, ["case:write", "suite:write"], target.Caller);
        var exchanged = await IngestBearer.ExchangeAsync(world.Client, secret);
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);
        var body = CaseRegistrationWorld.Body(
            "aaaaaaa1111111",
            [("a.spec.ts", CaseRegistrationWorld.Annotated(IdA)), ("b.spec.ts", CaseRegistrationWorld.Annotated(IdB))],
            CaseRegistrationWorld.Manifest(("smoke", "Smoke", FileIds)));

        var answer = await world.PushAsync(
            world.Client, CaseRegistrationWorld.WithBearer(exchanged.Text("token")!), body, target.Project);

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var cases = answer.Body.GetProperty("cases");
        cases.GetProperty("registered").GetInt32()
            .ShouldBe(2, "a case another project registered under the same file id is not this project's case");
        var caseIds = cases.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("case_id").GetGuid())
            .ToArray();
        var suite = answer.Body.GetProperty("suites").EnumerateArray().Single();

        return new Pushed(target, suite.GetProperty("suite_revision_id").GetGuid(), caseIds);
    }

    /// <summary>Plans a run over the pushed revision and reports every execution; answers the keys, ascending.</summary>
    private async Task<string[]> RunAndReportAsync(CaseRegistrationWorld world, Pushed push)
    {
        var target = push.Target;
        var runId = await CreateRunAsync(world, push);

        var planned = await RunCreationTests.PlannedKeysAsync(_fixture, world.Database, target.Org, runId);
        planned.Count.ShouldBe(4);
        planned.ShouldAllBe(row => push.CaseIds.Contains(row.CaseId));
        foreach (var row in planned)
        {
            FileIds.ShouldContain(row.AnnotationId.ToString("D"));
            row.Key.ShouldBe(ExecutionKey.Compute(row.AnnotationId, row.VariantHash, row.TargetEnv));
        }

        var answers = await RunCreationTests.ReportAsync(
            _fixture, world.Database, target.Org, target.Project, runId, planned.Select(row => (row.Key, row.ShardId)));
        answers.ShouldAllBe(answer => answer.Status == HttpStatusCode.OK);
        answers.Sum(answer => answer.Body.GetProperty("accepted").GetInt32()).ShouldBe(4);

        return [.. planned.Select(row => row.Key)];
    }

    private static async Task<Guid> CreateRunAsync(CaseRegistrationWorld world, Pushed push)
    {
        var (_, project, caller) = push.Target;
        var revision = await world.Client.SendAsync(HttpMethod.Get, $"/v1/suite-revisions/{push.SuiteRevision:D}", caller);
        revision.Status.ShouldBe(HttpStatusCode.OK, revision.ErrorMessage);
        var caseRevisions = revision.Body.GetProperty("members").EnumerateArray()
            .Select(member => member.GetProperty("case_revision_id").GetGuid())
            .ToArray();
        var environment = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{project}/environments/staging/revisions",
            caller,
            new { base_urls = new { web = "https://staging.example.test" }, dependency_versions = new { postgres = "18.0" } },
            NewKey());
        environment.Status.ShouldBe(HttpStatusCode.Created, environment.ErrorMessage);
        var manifest = RunCreationTests.Manifest(push.SuiteRevision, caseRevisions, variants: 2, shards: 2);
        manifest["environment_revision_id"] = environment.Id("revision_id").ToString();
        var manifestId = await RunCreationTests.UploadAsync(world.Client, caller, project, manifest);

        var run = await world.Client.SendAsync(
            HttpMethod.Post, $"/v1/projects/{project}/runs", caller, new { manifest_id = manifestId }, NewKey());
        run.Status.ShouldBe(HttpStatusCode.Created, run.ErrorMessage);

        return run.Id("run_id");
    }

    /// <summary>The case list and the execution plan of one project name its own two cases and file ids only.</summary>
    private static async Task AssertReadsOnlyOwnCasesAsync(CaseRegistrationWorld world, Pushed push)
    {
        var (_, project, caller) = push.Target;
        var list = await world.Client.SendAsync(HttpMethod.Get, $"/v1/projects/{project}/cases", caller);
        var plan = await world.Client.SendAsync(
            HttpMethod.Get, $"/v1/suite-revisions/{push.SuiteRevision:D}/execution-plan", caller);

        list.Status.ShouldBe(HttpStatusCode.OK, list.ErrorMessage);
        plan.Status.ShouldBe(HttpStatusCode.OK, plan.ErrorMessage);
        var listed = list.Body.GetProperty("items").EnumerateArray().ToList();
        listed.Select(item => item.GetProperty("id").GetGuid()).Order().ShouldBe(push.CaseIds.Order());
        listed.Select(item => item.GetProperty("annotation_id").GetString()).Order().ShouldBe(FileIds);
        foreach (var member in plan.Body.GetProperty("members").EnumerateArray())
        {
            push.CaseIds.ShouldContain(member.GetProperty("case_id").GetGuid());
            FileIds.ShouldContain(member.GetProperty("annotation_id").GetString());
        }
    }
}
