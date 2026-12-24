// Manual evidence in the release decision against a real PostgreSQL: the mode dispatch, the manual row and its
// inputs hash, the activation sweep and the parallel aggregation dedupe.
#pragma warning disable CA1861
using System.Data.Common;
using System.Net;
using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Releases;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Releases;
using Evidgate.Modules.Policy.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

[Trait("Category", "Docker")]
public sealed class ReleaseAggregationManualTests : IClassFixture<TenancyHostPool>
{
    private const string EmptyJson = "{}";
    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public ReleaseAggregationManualTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) => (_fixture, _hosts) = (fixture, hosts);

    [Fact]
    public async Task AutomatedPolicy_HashUnchanged()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "auto-hash", "active", ("web", 'a'));
        var policy = await InsertPolicyAsync(world, "{}", active: true, fill: 'a');
        var run = await ReleaseIntegrationTests.RunWithAsync(world, ReleaseIntegrationTests.Components(("web", 'a')));
        (await ReleaseIntegrationTests.BindAsync(world, release, run)).Status.ShouldBe(HttpStatusCode.Created);
        await InsertEvaluationAsync(world, run, policy, "PASS");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        (await ManualInputsAsync(world, release)).ShouldBeNull();
        (await ScalarAsync<string?>(world, release, "manual_inputs_hash")).ShouldBeNull();
        (await ScalarAsync<string>(world, release, "inputs_hash")).ShouldStartWith("sha256:");
    }

    [Fact]
    public async Task ActivatedRelease_NoRuns_Inconclusive_EndToEnd()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-empty", "active", ("web", 'a'));
        var policy = await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: true, fill: 'b');

        await RunSweepAndActivatedAsync(world, policy);

        var answer = await GetDecisionAsync(world, release);
        answer.GetProperty("status").GetString().ShouldBe("aggregated");
        answer.GetProperty("decision").GetString().ShouldBe("INCONCLUSIVE");
        answer.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()).ShouldContain("manual_evidence_missing");
        answer.GetProperty("manual_inputs").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AutomatedPolicy_ActivationWritesNothing()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "auto-activation", "active", ("web", 'a'));
        await InsertPolicyAsync(world, "{}", active: true, fill: 'c');
        var payload = JsonSerializer.Serialize(new { release_id = release });

        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await OpenScopeAsync(world, cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        world.Api.Services.GetRequiredService<ITaskHandlerRegistry>()
            .TryGet(ReleaseAggregateContract.ActivatedTaskType, out var handler).ShouldBeTrue();
        await handler!.InvokeAsync(payload, scope, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        (await DecisionCountAsync(world, release)).ShouldBe(0);
    }

    [Fact]
    public async Task RequiredCaseAbsentFromEveryRun_Inconclusive()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "selector-missing", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "SEL-A");
        var caseB = await SeedCaseAsync(world, "SEL-B");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        await LinkCaseAsync(world, requirement, caseB.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: 'd');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", null, "2026-12-24T10:00:00Z");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("INCONCLUSIVE");
        var reasons = await ReasonsAsync(world, release);
        reasons.ShouldContain("manual_case_not_executed");
        var inputs = await ManualInputsAsync(world, release);
        inputs!.ShouldContain(caseB.CaseId.ToString("D"));
    }

    [Fact]
    public async Task ManualOnly_AllPassed_Passes()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-pass", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "PASS-A");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: 'e');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", null, "2026-12-24T10:00:00Z");

        await AggregateAsync(world, release);

        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        (await ScalarAsync<string>(world, release, "completeness")).ShouldBe("complete");
        (await ReasonsAsync(world, release)).ShouldBeEmpty();
        (await ManualInputsAsync(world, release))!.ShouldContain(caseA.CaseId.ToString("D"));
        (await ScalarAsync<string>(world, release, "manual_inputs_hash")).ShouldStartWith("sha256:");
    }

    [Fact]
    public async Task NewClose_NewRow_OldRowUnchanged()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "manual-history", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "HIS-A");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        var body = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, body, active: true, fill: 'f');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "failed", null, "2026-12-24T10:00:00Z");
        await AggregateAsync(world, release);
        var before = await DecisionFirstRowAsync(world, release);
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", null, "2026-12-24T10:05:00Z");

        await AggregateAsync(world, release);

        (await DecisionCountAsync(world, release)).ShouldBe(2);
        (await DecisionRowsAsync(world, release)).ShouldContain(before);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
    }

    [Fact]
    public async Task StricterPolicy_ReaggregatesExistingPass_WithoutClose()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "stricter", "active", ("web", 'a'));
        var requirement = await SeedRequirementAsync(world);
        var caseA = await SeedCaseAsync(world, "STR-A");
        var caseB = await SeedCaseAsync(world, "STR-B");
        await LinkCaseAsync(world, requirement, caseA.CaseId);
        await LinkCaseAsync(world, requirement, caseB.CaseId);
        var loose = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        await InsertPolicyAsync(world, loose, active: true, fill: '1');
        await SeedRevisionAsync(world, release, ComponentHash(world, ("web", 'a')), [caseA], "passed", null, "2026-12-24T10:00:00Z");
        await AggregateAsync(world, release);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("PASS");
        var first = await DecisionFirstRowAsync(world, release);

        var strict = $$$"""{"release_evidence":"manual","manual_required":{"requirement_ids":["{{{requirement}}}"]}}""";
        var strictPolicy = await InsertPolicyAsync(world, strict, active: true, fill: '2');
        await RunSweepAndActivatedAsync(world, strictPolicy);

        (await DecisionCountAsync(world, release)).ShouldBe(2);
        (await ScalarAsync<string>(world, release, "decision")).ShouldBe("INCONCLUSIVE");
        (await ScalarAsync<Guid>(world, release, "policy_revision_id")).ShouldBe(strictPolicy);
        (await ManualInputsAsync(world, release))!.ShouldContain(caseB.CaseId.ToString("D"));
        (await DecisionRowsAsync(world, release)).ShouldContain(first);
    }

    [Fact]
    public async Task TwoParallelAggregations_OneRow()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "parallel", "active", ("web", 'a'));
        await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: true, fill: '3');

        var first = AggregateAsync(world, release);
        var second = AggregateAsync(world, release);
        var ids = await Task.WhenAll(first, second);

        ids[0].ShouldNotBeNull();
        ids[1].ShouldBe(ids[0]);
        (await DecisionCountAsync(world, release)).ShouldBe(1);
    }

    [Fact]
    public async Task StatementCount_SameForOneAndTwentyRevisions()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "statement-count", "active", ("web", 'a'));
        await InsertPolicyAsync(world, """{"release_evidence":"manual"}""", active: true, fill: '4');
        var caseSeed = await SeedCaseAsync(world, "CNT-A");
        var hash = ComponentHash(world, ("web", 'a'));
        await SeedRevisionAsync(world, release, hash, [caseSeed], "passed", null, "2026-12-24T10:00:00Z");
        var one = await CountedAggregateAsync(world, release);
        for (var minute = 1; minute <= 19; minute++)
        {
            await SeedRevisionAsync(
                world, release, hash, [caseSeed], minute % 2 == 0 ? "passed" : "failed", null,
                $"2026-12-24T10:{minute:00}:00Z");
        }

        var twenty = await CountedAggregateAsync(world, release);
        twenty.ShouldBe(one);
        twenty.ShouldBeLessThanOrEqualTo(12);
    }

    private async Task<Guid> InsertPolicyAsync(RunCreationTests.World world, string body, bool active, char fill)
    {
        var id = Guid.CreateVersion7();
        if (active)
        {
            await _fixture.ExecuteAsync(world.Database, $"update public.policy_revision set state = 'retired' where org_id = '{world.Org:D}' and project_id = '{world.Project:D}' and state = 'active'");
        }

        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
            select '{id:D}', '{world.Org:D}', '{world.Project:D}', coalesce(max(revision_no), 0) + 1,
                   'sha256:{new string(fill, 64)}', $json${body}$json$::jsonb, '{(active ? "active" : "draft")}', '{Guid.CreateVersion7():D}'
              from public.policy_revision where org_id = '{world.Org:D}' and project_id = '{world.Project:D}'
            """);
        return id;
    }

    private async Task<Guid> SeedRequirementAsync(RunCreationTests.World world)
    {
        var id = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.requirement (id, org_id, project_id, kind, title, head_version_no)
            values ('{id:D}', '{world.Org:D}', '{world.Project:D}', 'user_story', 'Manual selector requirement', 1);
            insert into public.requirement_version (id, org_id, project_id, requirement_id, version_no, body, content_hash, source)
            values ('{Guid.CreateVersion7():D}', '{world.Org:D}', '{world.Project:D}', '{id:D}', 1, 'Body', 'sha256:' || repeat('a', 64), 'manual');
            """);
        return id;
    }

    private async Task<SeededCase> SeedCaseAsync(RunCreationTests.World world, string code)
    {
        var (node, item, caseId, version) = (Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7());
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.feature_node (id, org_id, project_id, parent_id, kind, title, position)
            values ('{node:D}', '{world.Org:D}', '{world.Project:D}', null, 'module', '{code}', 0);
            insert into public.checklist_item (id, org_id, project_id, feature_node_id, title, priority, state, source, position)
            values ('{item:D}', '{world.Org:D}', '{world.Project:D}', '{node:D}', '{code}', 'high', 'active', 'manual', 0);
            insert into public.manual_test_case (id, org_id, project_id, checklist_item_id, code, title, steps, priority, state, source)
            values ('{caseId:D}', '{world.Org:D}', '{world.Project:D}', '{item:D}', '{code}', 'Case {code}',
                    {ManualRunJson.NoSteps}::jsonb, 'high', 'approved', 'manual');
            insert into public.authoring_version (id, org_id, project_id, entity_kind, entity_id, version_no, batch_id, change_kind, content, content_hash, source)
            values ('{version:D}', '{world.Org:D}', '{world.Project:D}', 'manual_test_case', '{caseId:D}', 1, gen_random_uuid(), 'create',
                    '{EmptyJson}'::jsonb, 'sha256:' || repeat('b', 64), 'manual');
            """);
        return new SeededCase(caseId, version, code);
    }

    private Task LinkCaseAsync(RunCreationTests.World world, Guid requirementId, Guid caseId) =>
        _fixture.ExecuteAsync(world.Database, $"""
            insert into public.requirement_link (id, org_id, project_id, requirement_id, requirement_version_id, checklist_item_id, manual_test_case_id)
            select gen_random_uuid(), org_id, project_id, requirement_id, id, null, '{caseId:D}'
              from public.requirement_version
             where org_id = '{world.Org:D}' and requirement_id = '{requirementId:D}'
            """);

    private async Task SeedRevisionAsync(
        RunCreationTests.World world,
        Guid releaseId,
        string componentsHash,
        SeededCase[] cases,
        string status,
        string? closedAt,
        string at)
    {
        var closed = closedAt ?? at;
        var run = Guid.CreateVersion7();
        var revision = Guid.CreateVersion7();
        var results = "[" + string.Join(",", cases.Select(c =>
            $$"""{"manual_test_case_id":"{{c.CaseId:D}}","authoring_version_id":"{{c.VersionId:D}}","status":"{{status}}"}""")) + "]";
        await _fixture.ExecuteAsync(world.Database, $"""
            insert into public.manual_run (id, org_id, project_id, name, build_label, release_id, state, closed_at, release_components_hash)
            values ('{run:D}', '{world.Org:D}', '{world.Project:D}', 'manual {at}', 'build-1', '{releaseId:D}', 'closed', '{closed}'::timestamptz, '{componentsHash}');
            insert into public.manual_evidence_revision (id, org_id, project_id, manual_run_id, release_id, release_components_hash, results, content_hash, closed_at, canonical_version)
            values ('{revision:D}', '{world.Org:D}', '{world.Project:D}', '{run:D}', '{releaseId:D}', '{componentsHash}',
                    $json${results}$json$::jsonb, 'sha256:' || repeat('c', 64), '{closed}'::timestamptz, 1);
            """);
    }

    private static string ComponentHash(RunCreationTests.World world, params (string Key, char Fill)[] components) =>
        ReleaseComponentSet.Hash(components.Select(c => new ReleaseComponentSetMember(c.Key, null, "sha256:" + new string(c.Fill, 64), world.EnvironmentRevision)));

    private Task InsertEvaluationAsync(RunCreationTests.World world, Guid run, Guid policy, string decision) =>
        _fixture.ExecuteAsync(world.Database, $"""
            insert into public.evaluation
              (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, manifest_hash, completeness,
               missing, outcome, decision, reasons, evaluator_version, mode, exceptions_hash, exceptions_as_of)
            select '{Guid.CreateVersion7():D}', '{world.Org:D}', '{run:D}', 1, p.id, p.hash, 'sha256:{new string('e', 64)}',
                   'complete', '{EmptyJson}', '{(decision == "FAIL" ? "has_failures" : "all_passed")}', '{decision}', '{EmptyJson}',
                   '1.0.0', 'live', 'sha256:{new string('f', 64)}', now()
              from public.policy_revision p where p.org_id = '{world.Org:D}' and p.id = '{policy:D}'
            """);

    private async Task RunSweepAndActivatedAsync(RunCreationTests.World world, Guid policyRevisionId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using (var scope = await OpenScopeAsync(world, cancellationToken))
        {
            await using var services = world.Api.Services.CreateAsyncScope();
            var handler = services.ServiceProvider.GetRequiredService<ReleaseManualSweepTaskHandler>();
            await handler.HandleAsync(new ReleaseManualSweepPayload(world.Project, policyRevisionId, null), scope, cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }

        var payloads = await _fixture.ColumnAsync<string>(
            world.Database,
            $"select payload::text from public.outbox where org_id = '{world.Org:D}' and task_type = '{ReleaseAggregateContract.ActivatedTaskType}'");
        foreach (var payload in payloads)
        {
            await using var scope = await OpenScopeAsync(world, cancellationToken);
            await using var services = world.Api.Services.CreateAsyncScope();
            world.Api.Services.GetRequiredService<ITaskHandlerRegistry>()
                .TryGet(ReleaseAggregateContract.ActivatedTaskType, out var handler).ShouldBeTrue();
            await handler!.InvokeAsync(payload, scope, cancellationToken);
            await scope.CommitAsync(cancellationToken);
        }
    }

    private static Task<ITenantScope> OpenScopeAsync(RunCreationTests.World world, CancellationToken cancellationToken) =>
        world.Api.Services.GetRequiredService<ITenantScopeFactory>().BeginAsync(world.Org, cancellationToken: cancellationToken);

    private static async Task<Guid?> AggregateAsync(RunCreationTests.World world, Guid release)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await OpenScopeAsync(world, cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var handler = services.ServiceProvider.GetRequiredService<AggregateReleaseDecisionCommandHandler>();
        var id = await handler.Handle(new AggregateReleaseDecisionCommand(release), cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return id;
    }

    private static async Task<int> CountedAggregateAsync(RunCreationTests.World world, Guid release)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await OpenScopeAsync(world, cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var scopes = services.ServiceProvider.GetRequiredService<ITenantScopeAccessor>();
        var db = new CountingTenantDb(services.ServiceProvider.GetRequiredService<ITenantDb>());
        var components = services.ServiceProvider.GetRequiredService<IReleaseComponentSetReader>();
        var manual = services.ServiceProvider.GetRequiredService<Evidgate.Modules.Authoring.Contracts.IManualEvidenceReader>();
        var handler = new AggregateReleaseDecisionCommandHandler(new ReleaseAggregationReader(db, scopes), db, scopes, components, manual);
        await handler.Handle(new AggregateReleaseDecisionCommand(release), cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return db.Statements;
    }

    private static async Task<JsonElement> GetDecisionAsync(RunCreationTests.World world, Guid release)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/releases/{release:D}/decision");
        world.Admin(request.Headers);
        using var response = await world.Client.SendAsync(request, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return document.RootElement.Clone();
    }

    private Task<T> ScalarAsync<T>(RunCreationTests.World world, Guid release, string column) =>
        _fixture.ScalarAsync<T>(
            world.Database,
            $"select {column} from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}' order by created_at desc, id desc limit 1");

    private Task<string?> ManualInputsAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ScalarAsync<string?>(
            world.Database,
            $"select manual_inputs::text from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}' order by created_at desc, id desc limit 1");

    private Task<IReadOnlyList<string>> ReasonsAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ColumnAsync<string>(
            world.Database,
            $"select unnest(reasons) from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}' order by 1");

    private Task<long> DecisionCountAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ScalarAsync<long>(world.Database, $"select count(*) from public.release_decision where org_id = '{world.Org:D}' and release_id = '{release:D}'");

    private Task<string> DecisionFirstRowAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"select to_jsonb(d)::text from public.release_decision d where d.org_id = '{world.Org:D}' and d.release_id = '{release:D}' order by d.id limit 1");

    private Task<string> DecisionRowsAsync(RunCreationTests.World world, Guid release) =>
        _fixture.ScalarAsync<string>(
            world.Database,
            $"""
            select coalesce(json_agg(d order by d.id)::text, '[]') from public.release_decision d
             where d.org_id = '{world.Org:D}' and d.release_id = '{release:D}'
            """);

    private sealed record SeededCase(Guid CaseId, Guid VersionId, string Code);

    private sealed class CountingTenantDb(ITenantDb inner) : ITenantDb
    {
        internal int Statements { get; private set; }

        public DbConnection Connection => inner.Connection;

        public DbTransaction Transaction => inner.Transaction;

        public Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default) { Statements++; return inner.QueryAsync<T>(sql, parameters, cancellationToken); }

        public Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default) { Statements++; return inner.QuerySingleOrDefaultAsync<T>(sql, parameters, cancellationToken); }

        public Task<int> ExecuteAsync(string sql, object? parameters = null, CancellationToken cancellationToken = default) { Statements++; return inner.ExecuteAsync(sql, parameters, cancellationToken); }

        public Task<T?> ScalarAsync<T>(string sql, object? parameters = null, CancellationToken cancellationToken = default) { Statements++; return inner.ScalarAsync<T>(sql, parameters, cancellationToken); }
    }
}
