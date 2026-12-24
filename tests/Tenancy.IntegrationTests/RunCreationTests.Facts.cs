using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

public sealed partial class RunCreationTests
{
    /// <summary>The facts reader's verdict counts come from the attempts admitted to the newest revision, latest attempt each.</summary>
    [Fact]
    public async Task Facts_CountsPassedFirstPassedLaterFailedAndMissing_FromNewestAdmission()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var caseRevision = world.Cases[0];
        var caseId = await CaseOfRevisionAsync(world, caseRevision);
        var run = await CreatedRunAsync(
            world,
            $$"""{"manifest_id":"{{await FourVariantManifestAsync(world)}}","origin":"ci"}""");
        var keys = await MatchingExecutionsAsync(world, run, caseRevision);
        keys.Count.ShouldBe(4);
        await InsertAttemptAsync(world, run, keys[0], caseId, 1, "passed");
        await InsertAttemptAsync(world, run, keys[1], caseId, 1, "failed");
        await InsertAttemptAsync(world, run, keys[1], caseId, 2, "passed");
        await InsertAttemptAsync(world, run, keys[2], caseId, 1, "failed");
        var revision = await InsertRevisionAsync(world, run);

        var facts = (await ReadAsync(world, caseId, run)).ShouldHaveSingleItem();

        facts.RunId.ShouldBe(run);
        facts.Canceled.ShouldBeFalse();
        facts.RevisionId.ShouldBe(revision);
        facts.RevisionNo.ShouldBe(1);
        facts.FinishedAt.ShouldNotBeNull();
        facts.FinishedAt.GetValueOrDefault().UtcDateTime.ShouldBe(await RevisionCreatedAtAsync(world, revision));
        facts.Origin.ShouldBe("ci");
        facts.TestCommit.ShouldBeNull();
        facts.EnvironmentRevisionId.ShouldBe(world.EnvironmentRevision);
        facts.ComponentsJson.ShouldBe("{}");
        facts.CaseRevisionId.ShouldBe(caseRevision);
        facts.CaseRevisions.ShouldBe(1);
        facts.Required.ShouldBe(4);
        facts.PassedFirst.ShouldBe(1);
        facts.PassedLater.ShouldBe(1);
        facts.AttemptNo.ShouldBe(2);
    }

    /// <summary>Only required planned executions count, and a skipped attempt passes nothing.</summary>
    [Fact]
    public async Task Facts_RequiredPlannedExecutionsOnly_AndSkippedAttemptDoesNotPass()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var caseRevision = world.Cases[0];
        var caseId = await CaseOfRevisionAsync(world, caseRevision);
        var run = await CreatedRunAsync(world, RunBody(await FourVariantManifestAsync(world)));
        var keys = await MatchingExecutionsAsync(world, run, caseRevision);
        await ExecuteAsync(
            world,
            "update public.planned_execution set required = false where org_id = @org and run_id = @run and execution_key = @key",
            ("org", world.Org),
            ("run", run),
            ("key", keys[3]));
        await InsertAttemptAsync(world, run, keys[0], caseId, 1, "skipped");
        await InsertAttemptAsync(world, run, keys[1], caseId, 1, "passed");
        await InsertRevisionAsync(world, run);

        var facts = (await ReadAsync(world, caseId, run)).ShouldHaveSingleItem();

        facts.Required.ShouldBe(3);
        facts.PassedFirst.ShouldBe(1);
        facts.PassedLater.ShouldBe(0);
        facts.AttemptNo.ShouldBe(1);
    }

    /// <summary>An attempt stamped after the admitted revision is not counted, and a newer revision admits it.</summary>
    [Fact]
    public async Task Facts_AttemptAfterAdmission_IsIgnored_UntilANewerRevisionAdmitsIt()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var caseRevision = world.Cases[0];
        var caseId = await CaseOfRevisionAsync(world, caseRevision);
        var run = await CreatedRunAsync(world, RunBody(world.ManifestId));
        var keys = await MatchingExecutionsAsync(world, run, caseRevision);
        await InsertAttemptAsync(world, run, keys[0], caseId, 1, "passed");
        var first = await InsertRevisionAsync(world, run);
        await InsertAttemptAsync(world, run, keys[1], caseId, 1, "passed", offsetSeconds: 3600);

        var before = (await ReadAsync(world, caseId, run)).ShouldHaveSingleItem();
        before.RevisionId.ShouldBe(first);
        before.PassedFirst.ShouldBe(1);
        before.AttemptNo.ShouldBe(1);

        var second = await InsertRevisionAsync(world, run, offsetSeconds: 7200);
        var after = (await ReadAsync(world, caseId, run)).ShouldHaveSingleItem();
        after.RevisionId.ShouldBe(second);
        after.RevisionNo.ShouldBe(2);
        after.PassedFirst.ShouldBe(2);
        after.AttemptNo.ShouldBe(1);
    }

    /// <summary>A canceled run has no revision and finishes at its last update.</summary>
    [Fact]
    public async Task Facts_CanceledRun_HasNoRevisionAndFinishesAtUpdatedAt()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var caseRevision = world.Cases[0];
        var caseId = await CaseOfRevisionAsync(world, caseRevision);
        var run = await CreatedRunAsync(world, RunBody(await FourVariantManifestAsync(world)));
        var updatedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await ExecuteAsync(
            world,
            """
            set session_replication_role = replica;
            update public.run set state = 'canceled', updated_at = @at, version = version + 1 where id = @run;
            set session_replication_role = origin;
            """,
            ("at", updatedAt),
            ("run", run));

        var facts = (await ReadAsync(world, caseId, run)).ShouldHaveSingleItem();

        facts.Canceled.ShouldBeTrue();
        facts.RevisionId.ShouldBeNull();
        facts.RevisionNo.ShouldBe(0);
        facts.FinishedAt.ShouldNotBeNull();
        facts.FinishedAt.GetValueOrDefault().UtcDateTime.ShouldBe(updatedAt);
        facts.Required.ShouldBe(4);
        facts.PassedFirst.ShouldBe(0);
        facts.PassedLater.ShouldBe(0);
        facts.AttemptNo.ShouldBeNull();
        facts.CaseRevisionId.ShouldBe(caseRevision);
    }

    /// <summary>A run without an evidence revision is unfinished: null revision and finish time, zero verdicts.</summary>
    [Fact]
    public async Task Facts_UnfinishedRun_HasNoRevisionOrFinishTime()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var caseRevision = world.Cases[0];
        var caseId = await CaseOfRevisionAsync(world, caseRevision);
        var run = await CreatedRunAsync(world, RunBody(await FourVariantManifestAsync(world)));

        var facts = (await ReadAsync(world, caseId, run)).ShouldHaveSingleItem();

        facts.Canceled.ShouldBeFalse();
        facts.RevisionId.ShouldBeNull();
        facts.RevisionNo.ShouldBe(0);
        facts.FinishedAt.ShouldBeNull();
        facts.Origin.ShouldBe("unknown");
        facts.Required.ShouldBe(4);
        facts.PassedFirst.ShouldBe(0);
        facts.PassedLater.ShouldBe(0);
        facts.AttemptNo.ShouldBeNull();
        facts.CaseRevisionId.ShouldBe(caseRevision);
        facts.CaseRevisions.ShouldBe(1);
        facts.EnvironmentRevisionId.ShouldBe(world.EnvironmentRevision);
    }

    /// <summary>The commit is the declared test commit, else the head sha, else null; no case gives zero executions.</summary>
    [Fact]
    public async Task Facts_TestCommitFallsBackToHeadSha_AndNullOrUnknownCaseHasNoExecutions()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var commit = new string('a', 40);
        var head = new string('b', 40);
        var onlyHead = new string('c', 40);
        var both = await CreatedRunAsync(world, RunBody(world.ManifestId));
        var headOnly = await CreatedRunAsync(world, RunBody(world.ManifestId));
        var neither = await CreatedRunAsync(world, RunBody(world.ManifestId));
        await SetCommitsAsync(world, both, commit, head);
        await SetCommitsAsync(world, headOnly, null, onlyHead);

        var facts = (await ReadAsync(world, null, both, headOnly, neither)).ToDictionary(row => row.RunId);

        facts[both].TestCommit.ShouldBe(commit);
        facts[headOnly].TestCommit.ShouldBe(onlyHead);
        facts[neither].TestCommit.ShouldBeNull();
        facts.Values.ShouldAllBe(row => row.Required == 0 && row.CaseRevisionId == null && row.CaseRevisions == 0);
        facts.Values.ShouldAllBe(row => row.AttemptNo == null);
    }

    /// <summary>Another project's run is not returned, and the component map comes back as stored.</summary>
    [Fact]
    public async Task Facts_OtherProjectsRun_IsNotReturned_AndComponentsAreAsStored()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var caseRevision = world.Cases[0];
        var caseId = await CaseOfRevisionAsync(world, caseRevision);
        var run = await CreatedRunAsync(
            world,
            "{\"manifest_id\":\"" + world.ManifestId + "\",\"components\":{\"web\":\"1.2.3\"}}");
        var otherProject = await SeedOtherProjectAsync(world);
        var otherRun = await InsertRunInAsync(world, otherProject);

        var facts = await ReadAsync(world, caseId, run, otherRun);

        var only = facts.ShouldHaveSingleItem();
        only.RunId.ShouldBe(run);
        only.ComponentsJson.ShouldBe(
            await ScalarAsync<string>(world, "select components::text from public.run where id = @id", ("id", run)));
    }

    /// <summary>A revision the finisher appends marks the run's pins for another stability check.</summary>
    [Fact]
    public async Task LateRevision_RequeuesTheRunsPins()
    {
        await using var world = await StartAsync(_fixture, hosts: _hosts);
        var script = await SeedScriptAsync(world, approved: true);
        var created = await CreateRunAsync(
            world,
            $$"""{"manifest_id":"{{world.ManifestId}}","origin":"ci","script_revisions":[{"script_id":"{{script.Script:D}}","content_hash":"{{script.Hash}}"}]}""");
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var run = created.Id("run_id");
        await ExecuteAsync(world, "delete from public.script_run_pending where org_id = @org and run_id = @run", ("org", world.Org), ("run", run));

        await using var services = world.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, Token);
        var finalization = await services.ServiceProvider.GetRequiredService<IReconcileFinisher>()
            .FinishAsync(run, new ReconcileComparison([], 2, 2, 0), ReconcileSettlement.AppendLateEvidence, Token);
        await scope.CommitAsync(Token);

        finalization.RevisionNo.ShouldBe(1);
        (await ScalarAsync<long>(
            world,
            "select count(*) from public.evidence_revision where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", run))).ShouldBe(1);
        var pending = await ColumnAsync(
            world,
            "select script_id::text || '|' || (checked_at is not null)::text from public.script_run_pending where org_id = @org and run_id = @run",
            ("org", world.Org),
            ("run", run));
        pending.ShouldBe([$"{script.Script:D}|true"]);
    }

    // ------------------------------------------------------------------ helpers

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<ScriptRunFacts>> ReadAsync(World world, Guid? testCaseId, params Guid[] runIds)
    {
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, Token);
        await using var services = world.Api.Services.CreateAsyncScope();
        return await services.ServiceProvider.GetRequiredService<IScriptRunFactsReader>()
            .ReadAsync(world.Project, testCaseId, runIds, Token);
    }

    private static async Task<Guid> CreatedRunAsync(World world, string body)
    {
        var answer = await CreateRunAsync(world, body);
        answer.Status.ShouldBe(HttpStatusCode.Created, answer.ErrorMessage);
        return answer.Id("run_id");
    }

    private Task<Guid> CaseOfRevisionAsync(World world, Guid testRevision) =>
        ScalarAsync<Guid>(world, "select case_id from public.test_revision where id = @id", ("id", testRevision));

    private async Task<List<string>> MatchingExecutionsAsync(World world, Guid runId, Guid caseRevision) =>
        await ColumnAsync(
            world,
            "select execution_key from public.planned_execution where org_id = @org and run_id = @run and case_revision_id = @rev order by execution_key",
            ("org", world.Org),
            ("run", runId),
            ("rev", caseRevision));

    private Task InsertAttemptAsync(
        World world,
        Guid runId,
        string executionKey,
        Guid caseId,
        int attemptNo,
        string status,
        double offsetSeconds = -3600) =>
        ExecuteAsync(
            world,
            """
            insert into public.case_attempt
              (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status, created_at)
            values (gen_random_uuid(), @org, @run, @key, @case, @attempt, @status, @status, now() + make_interval(secs => @offset))
            """,
            ("org", world.Org),
            ("run", runId),
            ("key", executionKey),
            ("case", caseId),
            ("attempt", attemptNo),
            ("status", status),
            ("offset", offsetSeconds));

    private async Task<Guid> InsertRevisionAsync(World world, Guid runId, double offsetSeconds = 0)
    {
        var revision = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            """
            insert into public.evidence_revision
              (id, org_id, run_id, revision_no, completeness, missing, outcome, event_watermark, manifest_hash, created_at)
            select @rev, r.org_id, r.id,
                   coalesce((select max(er.revision_no) from public.evidence_revision er
                              where er.org_id = r.org_id and er.run_id = r.id), 0) + 1,
                   'complete', '{}', 'has_failures', 0, m.manifest_hash, now() + make_interval(secs => @offset)
              from public.run r
              join public.manifest m on m.org_id = r.org_id and m.id = r.manifest_id
             where r.org_id = @org and r.id = @run
            """,
            ("rev", revision),
            ("org", world.Org),
            ("run", runId),
            ("offset", offsetSeconds));
        // The reader counts only finished runs; the replica role skips the state machine's edge triggers.
        await ExecuteAsync(
            world,
            """
            set session_replication_role = replica;
            update public.run set current_evidence_revision_id = @rev, state = 'complete' where id = @run;
            set session_replication_role = origin;
            """,
            ("rev", revision),
            ("run", runId));
        return revision;
    }

    /// <summary>A manifest that plans four executions of every case, so one run can show four different verdicts.</summary>
    private static async Task<Guid> FourVariantManifestAsync(World world)
    {
        var manifest = Manifest(world.SuiteRevision, world.Cases, variants: 4, shards: 2);
        manifest["environment_revision_id"] = world.EnvironmentRevision.ToString();
        return await UploadAsync(world.Client, world.Admin, world.Project, manifest);
    }

    private async Task<DateTime> RevisionCreatedAtAsync(World world, Guid revision)
    {
        var at = await ScalarAsync<DateTime>(
            world,
            "select created_at at time zone 'UTC' from public.evidence_revision where id = @id",
            ("id", revision));
        return DateTime.SpecifyKind(at, DateTimeKind.Utc);
    }

    private Task SetCommitsAsync(World world, Guid runId, string? testCommit, string? headSha) =>
        ExecuteAsync(
            world,
            """
            set session_replication_role = replica;
            update public.run set test_commit = nullif(@commit, ''), head_sha = nullif(@head, '') where id = @run;
            set session_replication_role = origin;
            """,
            ("commit", testCommit ?? string.Empty),
            ("head", headSha ?? string.Empty),
            ("run", runId));

    /// <summary>A run row of another project in the same organization, with a manifest of that project.</summary>
    private async Task<Guid> InsertRunInAsync(World world, Guid project)
    {
        var manifest = await ScalarAsync<Guid>(
            world,
            "select id from public.manifest where org_id = @org and project_id = @project limit 1",
            ("org", world.Org),
            ("project", project));
        var run = Guid.CreateVersion7();
        await ExecuteAsync(
            world,
            """
            insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, collection_deadline_at, late_window_minutes)
            select @run, m.org_id, m.project_id, m.id, m.suite_revision_id, m.environment_revision_id, now() + interval '1 hour', 60
              from public.manifest m where m.org_id = @org and m.id = @manifest
            """,
            ("run", run),
            ("org", world.Org),
            ("manifest", manifest));
        return run;
    }
}
