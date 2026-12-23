using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Evaluation;
using Evidgate.Modules.Policy.Application.Releases;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A failed_subset rerun created through the served route: its clean evaluation is stored as INCONCLUSIVE with
/// <c>subset_rerun</c>, a release it is bound to never passes, and the rerun link columns never change after insert.
/// </summary>
[Trait("Category", "Docker")]
public sealed class RerunDecisionTests : IClassFixture<TenancyHostPool>
{
    private const string FullRegressionPolicy = """{"required_suites":["smoke"]}""";

    private readonly PostgresTenancyFixture _fixture;
    private readonly TenancyHostPool _hosts;

    public RerunDecisionTests(PostgresTenancyFixture fixture, TenancyHostPool hosts) =>
        (_fixture, _hosts) = (fixture, hosts);

    private sealed record SeededRerun(Guid ParentRunId, Guid RerunRunId, Guid ParentRevisionId, string ManifestHash);

    [Fact]
    public async Task Evaluate_FailedSubsetRerunWithCleanEvidence_StoresInconclusiveSubsetRerun()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var rerun = await SeedRerunAsync(world);

        var evaluated = await EvaluateAsync(world, rerun.RerunRunId);

        evaluated.Decision.ShouldBe("INCONCLUSIVE");
        evaluated.Completeness.ShouldBe("complete");
        evaluated.Outcome.ShouldBe("all_passed");
        // A rerun of the failed part plans less than the suite the policy demands, and says both.
        evaluated.Reasons.ShouldBe(["subset_rerun", "suite_not_covered"]);
    }

    [Fact]
    public async Task Aggregate_ReleaseBoundToFailedSubsetRerun_IsInconclusiveNeverPass()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var rerun = await SeedRerunAsync(world);
        var components = $$"""{"web":"sha256:{{new string('a', 64)}}"}""";
        await ExecuteAsync(
            world,
            """
            set session_replication_role = replica;
            update public.run set components = cast(@components as jsonb) where org_id = @org and id = @run;
            set session_replication_role = origin;
            """,
            ("components", components),
            ("org", world.Org),
            ("run", rerun.RerunRunId));
        var release = await ReleaseIntegrationTests.ReleaseWithAsync(world, "subset-release", "active", ("web", 'a'));
        (await ReleaseIntegrationTests.BindAsync(world, release, rerun.RerunRunId))
            .Status.ShouldBe(HttpStatusCode.Created);

        await EvaluateAsync(world, rerun.RerunRunId);
        await AggregateAsync(world, release);

        (await _fixture.ColumnAsync<string>(
            world.Database,
            $"select decision from public.release_decision where org_id = '{world.Org}' and release_id = '{release}'"))
            .ShouldBe(["INCONCLUSIVE"]);
        (await _fixture.ColumnAsync<string>(
            world.Database,
            $"select unnest(reasons) from public.release_decision where org_id = '{world.Org}' and release_id = '{release}'"))
            .ShouldContain("component_inconclusive");
    }

    [Fact]
    public async Task Plan_FailedSubsetRerun_ExposesItsScopeAndItsOwnPlannedCount()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var rerun = await SeedRerunAsync(world);
        var parentPlanned = await ScalarAsync<long>(
            world,
            "select count(*) from public.planned_execution where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", rerun.ParentRunId));
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var plans = services.ServiceProvider.GetRequiredService<IOrchestratorEvaluationPlan>();
        var plan = await plans.GetEvaluationRunPlanAsync(world.Org, rerun.RerunRunId, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        plan.ShouldNotBeNull();
        plan.Scope.RerunScope.ShouldBe(RunScopeInfo.FailedSubset);
        plan.Scope.SourceEvidenceRevisionId.ShouldBe(rerun.ParentRevisionId);
        plan.Scope.IsSubset.ShouldBeTrue();
        plan.PlannedCount.ShouldBe(1);
        plan.Executions.Count.ShouldBe(1);
        plan.Executions.Count.ShouldBeLessThan((int)parentPlanned);
    }

    [Fact]
    public async Task Update_RerunLinkColumns_OwnerTriggerRefusesAndAppRoleHasNoPrivilege()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var rerun = await SeedRerunAsync(world);

        (await CaptureSuperuserErrorAsync(
            world,
            "update public.run set rerun_scope = 'full' where org_id = @org and id = @run",
            ("org", world.Org),
            ("run", rerun.RerunRunId))).SqlState.ShouldBe("23514");
        (await CaptureSuperuserErrorAsync(
            world,
            "update public.run set source_evidence_revision_id = @revision where org_id = @org and id = @run",
            ("revision", Guid.CreateVersion7()),
            ("org", world.Org),
            ("run", rerun.RerunRunId))).SqlState.ShouldBe("23514");

        // A refused statement aborts its transaction, so each refusal gets its own.
        await using (var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await app.CaptureErrorAsync(
                "update public.run set rerun_scope = 'full' where org_id = @org and id = @run",
                ("org", world.Org),
                ("run", rerun.RerunRunId))).SqlState.ShouldBe("42501");
        }

        await using (var app = await TenantScope.BeginAsync(_fixture.AppConnectionString(world.Database), world.Org))
        {
            (await app.CaptureErrorAsync(
                "update public.run set source_evidence_revision_id = @revision where org_id = @org and id = @run",
                ("revision", Guid.CreateVersion7()),
                ("org", world.Org),
                ("run", rerun.RerunRunId))).SqlState.ShouldBe("42501");
        }
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// A parent run left complete with one failed execution under a full-regression policy, then its failed_subset
    /// rerun created through <c>POST /v1/runs/{r}/rerun</c>; the rerun's own executions all pass.
    /// </summary>
    private async Task<SeededRerun> SeedRerunAsync(RunCreationTests.World world)
    {
        var (parentRunId, parentRevisionId, manifestHash) = await SeedParentAsync(world);
        var answer = await world.Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{parentRunId:D}/rerun",
            world.Admin,
            new { rerun_scope = "failed_subset" },
            NewKey());
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        var rerunRunId = answer.Id("run_id");
        answer.Body.GetProperty("parent_run_id").GetGuid().ShouldBe(parentRunId);
        answer.Body.GetProperty("rerun_scope").GetString().ShouldBe("failed_subset");

        await InsertAttemptsAsync(world, rerunRunId, failFirst: false);
        await InsertRevisionAsync(world, rerunRunId, manifestHash, "all_passed");
        return new SeededRerun(parentRunId, rerunRunId, parentRevisionId, manifestHash);
    }

    /// <summary>A complete parent run with one failed execution, pinned to a full-regression policy.</summary>
    private async Task<(Guid RunId, Guid RevisionId, string ManifestHash)> SeedParentAsync(RunCreationTests.World world)
    {
        var created = await RunCreationTests.CreateRunAsync(world, RunCreationTests.RunBody(world.ManifestId));
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var parentRunId = created.Id("run_id");
        var manifestHash = await ScalarAsync<string>(
            world,
            "select manifest_hash from public.manifest where org_id = @org and id = @manifest",
            ("org", world.Org),
            ("manifest", world.ManifestId));

        var policyId = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            """
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
            values (@policy, @org, @project, 1, @hash, cast(@body as jsonb), @created_by);
            update public.run set policy_revision_id = @policy where org_id = @org and id = @run;
            """,
            ("policy", policyId),
            ("org", world.Org),
            ("project", world.Project),
            ("hash", "sha256:" + new string('b', 64)),
            ("body", FullRegressionPolicy),
            ("created_by", Guid.CreateVersion7()),
            ("run", parentRunId));

        await InsertAttemptsAsync(world, parentRunId, failFirst: true);
        var parentRevisionId = await InsertRevisionAsync(world, parentRunId, manifestHash, "has_failures");
        await ExecuteAsync(
            world,
            """
            update public.run set current_evidence_revision_id = @revision where org_id = @org and id = @run;
            set session_replication_role = replica;
            update public.run set state = 'complete' where org_id = @org and id = @run;
            set session_replication_role = origin;
            """,
            ("revision", parentRevisionId),
            ("org", world.Org),
            ("run", parentRunId));
        return (parentRunId, parentRevisionId, manifestHash);
    }

    /// <summary>One attempt per planned execution of the run, all passing except optionally the first key.</summary>
    private async Task InsertAttemptsAsync(RunCreationTests.World world, Guid runId, bool failFirst)
    {
        await ExecuteAsync(
            world,
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status)
            select gen_random_uuid(), pe.org_id, pe.run_id, pe.execution_key, tr.case_id, 1, 'passed', 'passed'
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
             where pe.org_id = @org and pe.run_id = @run
               and not exists (
                 select 1 from public.case_attempt a
                  where a.org_id = pe.org_id and a.run_id = pe.run_id
                    and a.execution_key = pe.execution_key)
            """,
            ("org", world.Org),
            ("run", runId));
        var inserted = await ScalarAsync<long>(
            world,
            "select count(*) from public.case_attempt where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", runId));
        inserted.ShouldBeGreaterThan(0, "the run's plan must be written before its attempts");
        if (!failFirst)
        {
            return;
        }

        await ExecuteAsync(
            world,
            """
            update public.case_attempt set raw_status = 'failed', normalized_status = 'failed'
             where org_id = @org and run_id = @run
               and id = (select id from public.case_attempt
                          where org_id = @org and run_id = @run order by execution_key limit 1)
            """,
            ("org", world.Org),
            ("run", runId));
    }

    /// <summary>The run's first evidence revision, frozen over whatever attempts already exist.</summary>
    private async Task<Guid> InsertRevisionAsync(
        RunCreationTests.World world,
        Guid runId,
        string manifestHash,
        string outcome)
    {
        var revisionId = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            """
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash)
            values (@id, @org, @run, 1, 'complete', '{}', @outcome, 0, @manifest_hash)
            """,
            ("id", revisionId),
            ("org", world.Org),
            ("run", runId),
            ("outcome", outcome),
            ("manifest_hash", manifestHash));
        return revisionId;
    }

    private static async Task<EvaluationRecord> EvaluateAsync(RunCreationTests.World world, Guid runId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var handler = services.ServiceProvider.GetRequiredService<EvaluateRunCommandHandler>();
        var result = await handler.Handle(new EvaluateRunCommand(runId, 1, EvaluationMode.Live), cancellationToken);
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

    private async Task ExecuteAsync(
        RunCreationTests.World world,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>The server error of a superuser statement that must be refused.</summary>
    private async Task<PostgresException> CaptureSuperuserErrorAsync(
        RunCreationTests.World world,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await Should.ThrowAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
    }

    private async Task<T> ScalarAsync<T>(
        RunCreationTests.World world,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = await _fixture.OpenSuperuserAsync(world.Database);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }
}
