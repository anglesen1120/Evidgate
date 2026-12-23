using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Evaluation;
using Evidgate.Modules.Policy.Application.Releases;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A run whose manifest names fewer cases than the suite revision it pins is never a PASS under a policy that demands
/// the whole suite: not on its own, not through a release, not beside a rerun scope, and not when an older evaluator
/// already stored a PASS for the same run. Every test here uses one suite whose members carry the same variant params
/// as the manifests, so the only thing a narrow run lacks is a case.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SuiteCoverageDecisionTests(
    PostgresTenancyFixture fixture,
    TenancyHostPool hosts,
    ITestOutputHelper output) : IClassFixture<TenancyHostPool>
{
    private const string WholeSuitePolicy = "{}";
    private const string NamedSuitePolicy = """{"required_suites":["covered"]}""";
    private const string OlderEvaluator = "1.2.0";
    private const string SupersededMessage = "already exists under a different policy revision or evaluator version";

    /// <summary>The world plus a three-case suite revision and two manifests over it: all three cases, and two of them.</summary>
    private sealed record Cover(
        RunCreationTests.World World,
        Guid FullManifest,
        Guid NarrowManifest) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => World.DisposeAsync();
    }

    private sealed record Policy(Guid Id, string Hash);

    [Fact]
    public async Task Aggregate_ReleaseBoundToNarrowRun_IsInconclusiveNeverPass()
    {
        await using var cover = await StartCoverAsync();
        var world = cover.World;
        var policy = await InsertPolicyAsync(world, WholeSuitePolicy);
        var full = await CreateRunAsync(world, cover.FullManifest);
        var narrow = await CreateRunAsync(world, cover.NarrowManifest, ReleaseIntegrationTests.Components(("web", 'a')));
        await SeedEvidenceAsync(world, full, policy);
        await SeedEvidenceAsync(world, narrow, policy);

        // The positive control: the same suite, policy and clean evidence pass once every member is planned.
        var control = await EvaluateAsync(world, full, 1, EvaluationMode.Live);
        control.Decision.ShouldBe("PASS", string.Join(",", control.Reasons));

        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "narrow-release", "active", ("web", 'a'));
        (await ReleaseIntegrationTests.BindAsync(world, release, narrow)).Status.ShouldBe(HttpStatusCode.Created);
        var evaluated = await EvaluateAsync(world, narrow, 1, EvaluationMode.Live);
        evaluated.Decision.ShouldBe("INCONCLUSIVE");
        evaluated.Reasons.ShouldBe(["suite_not_covered"]);
        await AggregateAsync(world, release);

        var decisions = await fixture.ColumnAsync<string>(
            world.Database,
            $"select decision from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}'");
        var reasons = await fixture.ColumnAsync<string>(
            world.Database,
            $"select unnest(reasons) from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}'");
        output.WriteLine($"release decision: {string.Join(",", decisions)}; reasons: {string.Join(",", reasons)}");

        decisions.ShouldBe(["INCONCLUSIVE"]);
        reasons.ShouldContain("component_inconclusive");
    }

    [Fact]
    public async Task Evaluate_FailedSubsetRerunNarrowerThanSuite_KeepsBothReasons()
    {
        await using var cover = await StartCoverAsync();
        var world = cover.World;
        var policy = await InsertPolicyAsync(world, NamedSuitePolicy);
        var parent = await CreateRunAsync(world, cover.FullManifest);
        await SeedEvidenceAsync(world, parent, policy, failFirst: true);
        await CompleteParentAsync(world, parent);

        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{parent:D}/rerun",
            world.Admin,
            new { rerun_scope = "failed_subset" },
            NewKey());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var rerun = answer.Id("run_id");
        await SeedEvidenceAsync(world, rerun, policy: null);

        // The rerun planned one of the three members and its own executions all passed: two independent reasons.
        var evaluated = await EvaluateAsync(world, rerun, 1, EvaluationMode.Live);

        evaluated.Decision.ShouldBe("INCONCLUSIVE");
        evaluated.Completeness.ShouldBe("complete");
        evaluated.Outcome.ShouldBe("all_passed");
        evaluated.Reasons.Order(StringComparer.Ordinal).ToArray().ShouldBe(["subset_rerun", "suite_not_covered"]);
    }

    [Fact]
    public async Task Evaluate_StoredLivePassFromOlderEvaluator_SecondLiveRefusedAndShadowStoresInconclusive()
    {
        await using var cover = await StartCoverAsync();
        var world = cover.World;
        var (narrow, _) = await SeedNarrowRunWithStoredPassAsync(cover);
        var stored = await LiveRowAsync(world, narrow, 1);

        var refusal = await Should.ThrowAsync<InvalidOperationException>(() =>
            EvaluateAsync(world, narrow, 1, EvaluationMode.Live));
        refusal.Message.ShouldContain(SupersededMessage);

        (await CountAsync(world, narrow)).ShouldBe(1, "the refused live evaluation stored nothing");
        (await LiveRowAsync(world, narrow, 1)).ShouldBe(stored);
        (await fixture.ScalarAsync<string>(
            world.Database,
            $"select decision || '|' || evaluator_version from public.evaluation where org_id = '{world.Org:D}' "
            + $"and run_id = '{narrow:D}' and mode = 'live'")).ShouldBe("PASS|" + OlderEvaluator);

        var shadow = await EvaluateAsync(world, narrow, 1, EvaluationMode.Shadow);

        shadow.Decision.ShouldBe("INCONCLUSIVE");
        shadow.Reasons.ShouldBe(["suite_not_covered"]);
        (await CountAsync(world, narrow)).ShouldBe(2, "the shadow verdict is stored beside the live one");
        (await fixture.ScalarAsync<string>(
            world.Database,
            $"select decision || '|' || array_to_string(reasons, ',') from public.evaluation "
            + $"where org_id = '{world.Org:D}' and run_id = '{narrow:D}' and mode = 'shadow'"))
            .ShouldBe("INCONCLUSIVE|suite_not_covered");
        (await LiveRowAsync(world, narrow, 1)).ShouldBe(stored, "a shadow verdict never edits the live row");
    }

    [Fact]
    public async Task Evaluate_ReprocessedRevisionTwo_StoresNewLiveInconclusiveAndLeavesRevisionOnePassUntouched()
    {
        await using var cover = await StartCoverAsync();
        var world = cover.World;
        var (narrow, _) = await SeedNarrowRunWithStoredPassAsync(cover);
        var revisionOne = await LiveRowAsync(world, narrow, 1);
        var manifestHash = await ManifestHashAsync(world, cover.NarrowManifest);

        // Reprocessed evidence is a new revision of the same run: same attempts, same manifest, next revision number.
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{narrow:D}', 2,
                    'complete', array[]::text[], 'all_passed', 1, '{manifestHash}')
            """);

        var evaluated = await EvaluateAsync(world, narrow, 2, EvaluationMode.Live);

        evaluated.Decision.ShouldBe("INCONCLUSIVE");
        evaluated.Reasons.ShouldBe(["suite_not_covered"]);
        (await CountAsync(world, narrow, "and mode = 'live'")).ShouldBe(2);
        (await fixture.ScalarAsync<string>(
            world.Database,
            $"select decision || '|' || array_to_string(reasons, ',') from public.evaluation "
            + $"where org_id = '{world.Org:D}' and run_id = '{narrow:D}' and evidence_revision = 2 and mode = 'live'"))
            .ShouldBe("INCONCLUSIVE|suite_not_covered");
        (await LiveRowAsync(world, narrow, 1)).ShouldBe(revisionOne, "revision 1 keeps the verdict it was given");
    }

    // ------------------------------------------------------------------ world

    /// <summary>
    /// An org with three cases, a suite revision whose members all carry <c>browser=b0</c>, and two manifests over that
    /// revision with one <c>browser=b0</c> variant: one plans every case, the other only the first two.
    /// </summary>
    private async Task<Cover> StartCoverAsync()
    {
        var world = await RunCreationTests.StartAsync(fixture, cases: 3, hosts: hosts);
        try
        {
            var suite = await world.Client.SendAsync(
                HttpMethod.Post,
                $"/v1/projects/{world.Project}/suites",
                world.Admin,
                new { name = "Covered", slug = "covered" },
                NewKey());
            suite.Status.ShouldBe(HttpStatusCode.Created, suite.ErrorMessage);
            var members = world.Cases
                .Select(id => new { case_revision_id = id, @params = new { browser = "b0" } })
                .ToArray();
            var revision = await world.Client.SendAsync(
                HttpMethod.Post,
                $"/v1/suites/{suite.Id()}/revisions",
                world.Admin,
                new { members },
                NewKey());
            revision.Status.ShouldBe(HttpStatusCode.Created, revision.ErrorMessage);
            var suiteRevision = revision.Id("suite_revision_id");

            var full = await UploadManifestAsync(world, suiteRevision, world.Cases);
            var narrow = await UploadManifestAsync(world, suiteRevision, world.Cases[..2]);
            return new Cover(world, full, narrow);
        }
        catch
        {
            await world.DisposeAsync();
            throw;
        }
    }

    private static Task<Guid> UploadManifestAsync(RunCreationTests.World world, Guid suiteRevision, Guid[] cases)
    {
        var manifest = RunCreationTests.Manifest(suiteRevision, cases, variants: 1, shards: 1);
        manifest["environment_revision_id"] = world.EnvironmentRevision.ToString();
        return RunCreationTests.UploadAsync(world.Client, world.Admin, world.Project, manifest);
    }

    private static async Task<Guid> CreateRunAsync(
        RunCreationTests.World world,
        Guid manifestId,
        string? componentsJson = null)
    {
        var body = componentsJson is null
            ? RunCreationTests.RunBody(manifestId)
            : $$"""{"manifest_id":"{{manifestId:D}}","components":{{componentsJson}}}""";
        var created = await RunCreationTests.CreateRunAsync(world, body);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return created.Id("run_id");
    }

    private async Task<Policy> InsertPolicyAsync(RunCreationTests.World world, string body)
    {
        var policy = new Policy(
            Guid.CreateVersion7(),
            "sha256:" + Guid.CreateVersion7().ToString("N") + Guid.CreateVersion7().ToString("N"));
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
            values ('{policy.Id:D}', '{world.Org:D}', '{world.Project:D}', 1, '{policy.Hash}',
                    '{body}'::jsonb, '{Guid.CreateVersion7():D}')
            """);
        return policy;
    }

    /// <summary>
    /// Passing attempts for every planned execution (the first one failing when asked) and the run's first complete
    /// evidence revision, pinned to <paramref name="policy"/> when one is given.
    /// </summary>
    private async Task SeedEvidenceAsync(
        RunCreationTests.World world,
        Guid runId,
        Policy? policy,
        bool failFirst = false)
    {
        var pin = policy is null
            ? string.Empty
            : $"update public.run set policy_revision_id = '{policy.Id:D}' where org_id = '{world.Org:D}' and id = '{runId:D}';";
        var fail = failFirst
            ? $"""
              update public.case_attempt set raw_status = 'failed', normalized_status = 'failed'
               where org_id = '{world.Org:D}' and run_id = '{runId:D}'
                 and id = (select id from public.case_attempt
                            where org_id = '{world.Org:D}' and run_id = '{runId:D}' order by execution_key limit 1);
              """
            : string.Empty;
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            {pin}
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 1, 'passed', 'passed'
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = '{world.Org:D}' and pe.run_id = '{runId:D}'
               and not exists (
                 select 1 from public.case_attempt a
                  where a.org_id = pe.org_id and a.run_id = pe.run_id and a.execution_key = pe.execution_key);
            {fail}
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
            select '{Guid.CreateVersion7():D}', r.org_id, r.id, 1, 'complete', array[]::text[],
                   '{(failFirst ? "has_failures" : "all_passed")}', 0, m.manifest_hash
              from public.run r
              join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
             where r.org_id = '{world.Org:D}' and r.id = '{runId:D}';
            """);
    }

    /// <summary>Leaves the parent complete on its failing revision, the state a rerun is allowed from.</summary>
    private async Task CompleteParentAsync(RunCreationTests.World world, Guid runId) =>
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            update public.run set current_evidence_revision_id = (
                select id from public.evidence_revision
                 where org_id = '{world.Org:D}' and run_id = '{runId:D}' and revision_no = 1)
             where org_id = '{world.Org:D}' and id = '{runId:D}';
            set session_replication_role = replica;
            update public.run set state = 'complete' where org_id = '{world.Org:D}' and id = '{runId:D}';
            set session_replication_role = origin;
            """);

    /// <summary>
    /// The narrow run with clean evidence and the live PASS an older evaluator stored for revision 1, as the
    /// verdict a deployment upgrade finds already in the table.
    /// </summary>
    private async Task<(Guid RunId, Policy Policy)> SeedNarrowRunWithStoredPassAsync(Cover cover)
    {
        var world = cover.World;
        var policy = await InsertPolicyAsync(world, WholeSuitePolicy);
        var narrow = await CreateRunAsync(world, cover.NarrowManifest);
        await SeedEvidenceAsync(world, narrow, policy);
        var manifestHash = await ManifestHashAsync(world, cover.NarrowManifest);
        await fixture.ExecuteAsync(
            world.Database,
            $"""
            insert into public.evaluation
              (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash,
               completeness, missing, outcome, decision, reasons, evaluator_version, mode,
               exceptions_hash, exceptions_as_of)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{narrow:D}', 1, '{policy.Id:D}', '{policy.Hash}',
                    '{manifestHash}', 'complete', array[]::text[], 'all_passed', 'PASS', array['scope_build_policy_pinned'],
                    '{OlderEvaluator}', 'live', 'sha256:{new string('e', 64)}', now())
            """);
        return (narrow, policy);
    }

    // ------------------------------------------------------------------ reads and handlers

    private Task<string> ManifestHashAsync(RunCreationTests.World world, Guid manifestId) =>
        fixture.ScalarAsync<string>(
            world.Database,
            $"select manifest_hash from public.manifest where org_id = '{world.Org:D}' and id = '{manifestId:D}'");

    /// <summary>The whole stored live row of one revision as text, so an unchanged row compares equal byte for byte.</summary>
    private Task<string> LiveRowAsync(RunCreationTests.World world, Guid runId, int revisionNo) =>
        fixture.ScalarAsync<string>(
            world.Database,
            $"select to_jsonb(e)::text from public.evaluation e where e.org_id = '{world.Org:D}' "
            + $"and e.run_id = '{runId:D}' and e.evidence_revision = {revisionNo} and e.mode = 'live'");

    private Task<long> CountAsync(RunCreationTests.World world, Guid runId, string extra = "") =>
        fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.evaluation where org_id = '{world.Org:D}' and run_id = '{runId:D}' {extra}");

    private static async Task<EvaluationRecord> EvaluateAsync(
        RunCreationTests.World world,
        Guid runId,
        int revisionNo,
        EvaluationMode mode)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var handler = services.ServiceProvider.GetRequiredService<EvaluateRunCommandHandler>();
        var result = await handler.Handle(new EvaluateRunCommand(runId, revisionNo, mode), cancellationToken);
        await scope.CommitAsync(cancellationToken);
        result.IsSuccess.ShouldBeTrue("the evaluation handler raises instead of returning a failure");
        return result.Value;
    }

    private static async Task AggregateAsync(RunCreationTests.World world, Guid releaseId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        await services.ServiceProvider.GetRequiredService<AggregateReleaseDecisionCommandHandler>()
            .Handle(new AggregateReleaseDecisionCommand(releaseId), cancellationToken);
        await scope.CommitAsync(cancellationToken);
    }
}
