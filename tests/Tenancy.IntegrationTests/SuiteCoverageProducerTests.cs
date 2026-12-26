using System.Globalization;
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Catalog.Contracts;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Policy.Application.Evaluation;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.IngestQaRequests;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A producer holding only a CI bearer uploads a manifest, creates the run, streams events and finalizes its shards
/// through the real routes; the run is then reconciled and evaluated and the verdict is read back from
/// <c>GET /v1/runs/{r}/decision</c>. The suite revision has three required cases, so what the manifest plans decides
/// whether a policy that demands the whole suite may be answered with PASS.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SuiteCoverageProducerTests(PostgresTenancyFixture fixture)
{
    private const string Pinned = "scope_build_policy_pinned";
    private const string NotCovered = "suite_not_covered";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>One suite member: a case index, the browser variant it requires, and whether the suite requires it.</summary>
    private sealed record Member(int Case, string Browser = "b0", bool Required = true);

    /// <summary>One suite revision; a draft revision is never published.</summary>
    private sealed record Revision(Member[] Members, bool Published = true);

    /// <summary>
    /// The suite revisions that exist, the one the manifest names, the cases it plans (each in the variant <c>b0</c>),
    /// how many cases are registered and how many shards the manifest cuts the plan into.
    /// </summary>
    private sealed record Layout(Revision[] Revisions, int Named, int[] Planned, int Cases = 3, int Shards = 1);

    private sealed record Scene(
        TenancyApiFactory Host,
        HttpClient Anonymous,
        HttpClient Producer,
        string Database,
        Guid User,
        Guid Org,
        Guid Project) : IAsyncDisposable
    {
        public Action<System.Net.Http.Headers.HttpRequestHeaders> Admin => TenancyApiFactory.Resolved(user: User, orgHeader: Org);

        public async ValueTask DisposeAsync()
        {
            Producer.Dispose();
            Anonymous.Dispose();
            await Host.DisposeAsync();
        }
    }

    private static Member[] Three => [new(0), new(1), new(2)];

    private static Layout LayoutOf(string name) => name switch
    {
        // The manifest plans one of the suite's three required cases.
        "narrow" => new([new(Three)], 0, [0]),
        "full" => new([new(Three)], 0, [0, 1, 2]),
        // Two required members and one optional member the manifest leaves out.
        "optional_missing" => new([new([new(0), new(1), new(2, Required: false)])], 0, [0, 1]),
        // One case required in two variants; the manifest plans one of them.
        "variant_missing" => new([new([new(0, "b0"), new(0, "b1")])], 0, [0], Cases: 1),
        // The manifest plans every member and one more case the suite never listed.
        "non_member" => new([new(Three)], 0, [0, 1, 2, 3], Cases: 4),
        // Two of the three cases, one per shard.
        "two_shards" => new([new(Three)], 0, [0, 1], Shards: 2),
        // An older, narrower revision is published first and the head revision is the whole suite.
        "older_published" => new([new([new(0)]), new(Three)], 0, [0]),
        // The head revision is the whole suite; a second revision of one case is never published.
        "draft" => new([new(Three), new([new(0)], Published: false)], 1, [0]),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    private static string PolicyOf(string kind, string[] caseNames) => kind switch
    {
        "empty" => "{}",
        "suite" => "{\"required_suites\":[\"smoke\"]}",
        "case0" => "{\"required_cases\":[\"" + caseNames[0] + "\"]}",
        "case0_and_suite" => "{\"required_cases\":[\"" + caseNames[0] + "\"],\"required_suites\":[\"smoke\"]}",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    // ------------------------------------------------------------------ the verdict follows suite coverage

    [Theory]
    [InlineData("narrow", "empty", "INCONCLUSIVE", NotCovered)]
    [InlineData("narrow", "suite", "INCONCLUSIVE", NotCovered)]
    [InlineData("narrow", "case0", "PASS", Pinned)]
    [InlineData("narrow", "case0_and_suite", "INCONCLUSIVE", NotCovered)]
    [InlineData("full", "empty", "PASS", Pinned)]
    [InlineData("full", "suite", "PASS", Pinned)]
    [InlineData("full", "case0_and_suite", "PASS", Pinned)]
    [InlineData("optional_missing", "empty", "PASS", Pinned)]
    [InlineData("variant_missing", "empty", "INCONCLUSIVE", NotCovered)]
    [InlineData("non_member", "empty", "PASS", Pinned)]
    public async Task Verdict_FollowsHowMuchOfTheSuiteTheManifestPlans(
        string layout, string policy, string decision, string reason)
    {
        var answer = await DriveAsync(LayoutOf(layout), policy);

        AssertVerdict(answer, decision, reason);
    }

    [Fact]
    public async Task FailingCase_InANarrowManifest_StillFailsTheRun()
    {
        var answer = await DriveAsync(LayoutOf("narrow"), "empty", failCase: 0);

        AssertVerdict(answer, "FAIL", "required_assertion_failed");
    }

    [Fact]
    public async Task NarrowManifest_WithAShardNeverFinalized_IsInconclusiveForBothReasons()
    {
        var answer = await DriveAsync(LayoutOf("two_shards"), "empty", openShard: "shard-2");

        answer.Text("decision").ShouldBe("INCONCLUSIVE");
        var reasons = ReasonsOf(answer);
        reasons.ShouldContain("missing_shard");
        reasons.ShouldContain(NotCovered);
    }

    // ------------------------------------------------------------------ known open gap

    /// <summary>
    /// KNOWN OPEN GAP, pinned as it behaves today: upload and run create only check that the named suite revision belongs
    /// to the project, so a producer may name an older, narrower published revision, or a revision nobody published, and
    /// the run is judged against exactly that revision. A policy demanding "the whole suite" is then satisfied by the
    /// narrow revision's own members. When the server starts refusing such a revision, this test must change with it.
    /// </summary>
    [Theory]
    [InlineData("older_published")]
    [InlineData("draft")]
    public async Task KnownGap_ProducerNamingAnotherRevisionOfTheSuite_IsJudgedAgainstThatRevision(string layout)
    {
        var answer = await DriveAsync(LayoutOf(layout), "empty");

        AssertVerdict(answer, "PASS", Pinned);
    }

    // ------------------------------------------------------------------ the run, as the producer drives it

    private async Task<ApiAnswer> DriveAsync(
        Layout layout, string policy, int? failCase = null, string? openShard = null)
    {
        await using var scene = await StartAsync();
        var cases = await ManifestTests.SeedCasesAsync(fixture, scene.Host, scene.Org, scene.Project, scene.Database, layout.Cases);
        var names = new string[cases.Length];
        for (var i = 0; i < cases.Length; i++)
        {
            names[i] = await fixture.ScalarAsync<string>(
                scene.Database,
                "select c.name from public.test_case c join public.test_revision r on r.org_id = c.org_id and r.case_id = c.id "
                + $"where r.id = '{cases[i]:D}'");
        }

        await PinPolicyAsync(scene, PolicyOf(policy, names));
        var revisions = await CreateRevisionsAsync(scene, cases, layout);
        var environment = await CreateEnvironmentAsync(scene);

        var manifest = ManifestUnitTests.Build(
            revisions[layout.Named],
            [.. layout.Planned.Select(index => cases[index])],
            [new Dictionary<string, string> { ["browser"] = "b0" }],
            ["staging"],
            layout.Shards);
        manifest["environment_revision_id"] = environment.ToString();
        var upload = await ManifestVariantParamsEquivalenceTests.UploadAsync(scene.Producer, _ => { }, scene.Project, manifest.ToJsonString());
        upload.Status.ShouldBe(HttpStatusCode.Created, upload.ErrorMessage);

        var created = await scene.Producer.SendAsync(
            HttpMethod.Post, $"/v1/projects/{scene.Project}/runs", _ => { }, new { manifest_id = upload.Id("manifest_id") }, NewKey());
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");

        await ReportAsync(scene, runId, upload.Text("manifest_hash")!, cases, failCase, openShard);
        if (openShard is not null)
        {
            // The deadline is the database clock's: past it the open shard is missing_shard instead of a wait.
            await fixture.ExecuteAsync(
                scene.Database,
                $"update public.run set collection_deadline_at = now() - interval '1 second' where id = '{runId:D}'");
        }

        await EvaluateAsync(
            scene.Host.Services, scene.Org, runId, await ReconcileAsync(scene.Host.Services, scene.Org, runId));

        var decision = await scene.Producer.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}/decision", _ => { });
        decision.Status.ShouldBe(HttpStatusCode.OK, decision.ErrorMessage);
        decision.Text("status").ShouldBe("evaluated");

        return decision;
    }

    /// <summary>Events and a finalize per shard the producer reports; an open shard is never reported at all.</summary>
    private async Task ReportAsync(
        Scene scene, Guid runId, string manifestHash, Guid[] cases, int? failCase, string? openShard)
    {
        var plan = await fixture.ColumnAsync<string>(
            scene.Database,
            "select shard_id || '|' || execution_key || '|' || case_revision_id from public.planned_execution "
            + $"where org_id = '{scene.Org:D}' and run_id = '{runId:D}' order by shard_id, execution_key");

        foreach (var shard in plan.Select(row => row.Split('|')).GroupBy(parts => parts[0]))
        {
            if (shard.Key == openShard)
            {
                continue;
            }

            var events = new List<object>();
            foreach (var parts in shard)
            {
                var failing = failCase is { } index && cases[index] == Guid.Parse(parts[2]);
                events.Add(Event(
                    Guid.CreateVersion7(), parts[1], events.Count + 1L, shard.Key, status: failing ? "failed" : "passed"));
            }

            var posted = await PostEventsAsync(scene.Producer, runId, Batch([.. events]));
            posted.Status.ShouldBe(HttpStatusCode.OK, posted.ErrorMessage);

            var finalized = await scene.Producer.SendAsync(
                HttpMethod.Post,
                $"/v1/runs/{runId:D}/finalize",
                _ => { },
                new
                {
                    producer_id = shard.Key,
                    shard = int.Parse(shard.Key["shard-".Length..], CultureInfo.InvariantCulture),
                    last_sequence = events.Count,
                    count = events.Count,
                    manifest_hash = manifestHash,
                },
                NewKey());
            finalized.Status.ShouldBe(HttpStatusCode.Accepted, finalized.ErrorMessage);
        }
    }

    /// <summary>One reconcile attempt and its freeze, in one tenant transaction; returns the frozen revision's number.</summary>
    internal static async Task<int> ReconcileAsync(IServiceProvider host, Guid org, Guid runId)
    {
        await using var services = host.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(org, null, false, Token);
        var outcome = await services.ServiceProvider.GetRequiredService<IRunReconciler>()
            .ReconcileAsync(runId, lateTrigger: false, reprocessTrigger: false, Token);
        outcome.Disposition.ShouldBe(ReconcileDisposition.Compared);
        var finalization = await services.ServiceProvider.GetRequiredService<IReconcileFinisher>().FinishAsync(
            runId,
            outcome.Comparison.ShouldNotBeNull(),
            ReconcileSettlement.DecideCollection,
            Token);
        await scope.CommitAsync(Token);

        return finalization.ShouldNotBeNull().RevisionNo;
    }

    /// <summary>The live evaluation of the frozen revision, as the queue's frozen-evidence task would run it.</summary>
    internal static async Task EvaluateAsync(IServiceProvider host, Guid org, Guid runId, int revisionNo)
    {
        await using var scope = await host.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(org, cancellationToken: Token);
        await using var services = host.CreateAsyncScope();
        var result = await services.ServiceProvider.GetRequiredService<EvaluateRunCommandHandler>()
            .Handle(new EvaluateRunCommand(runId, revisionNo, EvaluationMode.Live), Token);
        await scope.CommitAsync(Token);

        result.IsSuccess.ShouldBeTrue("the evaluation handler raises instead of returning a failure");
    }

    // ------------------------------------------------------------------ the world

    /// <summary>An org, its project and a producer client carrying the bearer an ingest token is exchanged for.</summary>
    private async Task<Scene> StartAsync()
    {
        var database = await fixture.SharedDatabaseAsync();
        var host = TenancyApiFactory.Ci(fixture.AppConnectionString(database));
        var anonymous = host.CreateClient();
        try
        {
            var user = Guid.CreateVersion7();
            var org = await CreateOrgAsync(anonymous, user, Unique.Slug("acme"));
            var project = await CreateProjectAsync(anonymous, user, org, Unique.Slug("checkout"));
            var (secret, _) = await IngestBearer.CreateTokenAsync(
                anonymous, TenancyApiFactory.Resolved(user: user, orgHeader: org), project, "pipeline");
            var producer = await IngestBearer.BearerClientAsync(host, anonymous, secret);

            return new Scene(host, anonymous, producer, database, user, org, project);
        }
        catch
        {
            anonymous.Dispose();
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// The project's active policy and the pointer run creation reads to pin it, so both exist before the run does.
    /// </summary>
    private Task PinPolicyAsync(Scene scene, string body)
    {
        var revision = Guid.CreateVersion7();

        return fixture.ExecuteAsync(
            scene.Database,
            $"""
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
            values ('{revision:D}', '{scene.Org:D}', '{scene.Project:D}', 1,
                    'sha256:{new string('d', 64)}', '{body}'::jsonb, 'active', '{scene.User:D}');
            insert into public.policy_activation (id, org_id, project_id, policy_revision_id, mode, activated_by)
            values ('{Guid.CreateVersion7():D}', '{scene.Org:D}', '{scene.Project:D}', '{revision:D}', 'advisory',
                    '{scene.User:D}')
            """);
    }

    /// <summary>One suite, its revisions in layout order, published as the layout says; returns the revision ids.</summary>
    private static async Task<Guid[]> CreateRevisionsAsync(Scene scene, Guid[] cases, Layout layout)
    {
        var suite = await scene.Anonymous.SendAsync(
            HttpMethod.Post, $"/v1/projects/{scene.Project}/suites", scene.Admin, new { name = "Smoke", slug = "smoke" }, NewKey());
        suite.Status.ShouldBe(HttpStatusCode.Created, suite.ErrorMessage);

        var ids = new List<Guid>();
        foreach (var revision in layout.Revisions)
        {
            var members = revision.Members
                .Select(member => (object)new
                {
                    case_revision_id = cases[member.Case],
                    @params = new { browser = member.Browser },
                    required = member.Required,
                })
                .ToArray();
            var created = await scene.Anonymous.SendAsync(
                HttpMethod.Post, $"/v1/suites/{suite.Id()}/revisions", scene.Admin, new { members }, NewKey());
            created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
            ids.Add(created.Id("suite_revision_id"));
            if (revision.Published)
            {
                await PublishAsync(scene, ids[^1]);
            }
        }

        return [.. ids];
    }

    /// <summary>Publishes through the module contract, as the publish path does; no route does it.</summary>
    private static async Task PublishAsync(Scene scene, Guid revision)
    {
        await using var services = scene.Host.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(scene.Org, null, false, Token);
        (await services.ServiceProvider.GetRequiredService<ICatalogContracts>().PublishSuiteRevisionAsync(revision, Token)).ShouldBeTrue();
        await scope.CommitAsync(Token);
    }

    private static async Task<Guid> CreateEnvironmentAsync(Scene scene)
    {
        var environment = await scene.Anonymous.SendAsync(
            HttpMethod.Post,
            $"/v1/projects/{scene.Project}/environments/staging/revisions",
            scene.Admin,
            new { base_urls = new { web = "https://staging.example.test" }, dependency_versions = new { postgres = "18.0" } },
            NewKey());
        environment.Status.ShouldBe(HttpStatusCode.Created, environment.ErrorMessage);

        return environment.Id("revision_id");
    }

    // ------------------------------------------------------------------ reading the verdict

    private static string[] ReasonsOf(ApiAnswer answer) =>
        [.. answer.Body.GetProperty("reasons").EnumerateArray().Select(reason => reason.GetString()!)];

    /// <summary>Exact, so a suite token that never resolves (adding <c>missing_result</c>) cannot slip through.</summary>
    private static void AssertVerdict(ApiAnswer answer, string decision, string reason)
    {
        answer.Text("decision").ShouldBe(decision);
        ReasonsOf(answer).ShouldBe([reason]);
    }
}
