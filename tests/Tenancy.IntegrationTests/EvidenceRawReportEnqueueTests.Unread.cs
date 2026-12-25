// The run's answer around a report whose results are not read yet, or never will be: the reconciler waits for an open
// parse, the freeze records the gap, a later upload replaces it, and the report list says which and why.
using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Application.Reports;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class EvidenceRawReportEnqueueTests
{
    private static readonly byte[] TruncatedBody = PadToCap("<testsuite tests=\"1\"><testcase name=\"probe\"");

    private static readonly byte[] SecondCaseBody =
        PadToCap("<testsuite tests=\"1\"><testcase name=\"second\" time=\"0.012\"/></testsuite>");

    private static readonly byte[] NothingMappedBody =
        PadToCap("<testsuite tests=\"1\"><testcase name=\"nobody\" time=\"0.012\"/></testsuite>");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreadReport_SameFinalAnswerWhetherTheRunIsFinalizedBeforeOrAfterTheParse(bool finalizeFirst)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await UploadReportAsync(world, runId, MappableUploadBody);

        if (finalizeFirst)
        {
            await CloseCollectionAsync(world, runId);
            (await ReconcileAsync(world, runId)).ShouldBeFalse("the run waits for its report");
            (await RevisionsAsync(world, runId)).ShouldBeEmpty();
            (await UnreadAsync(world, runId)).ShouldHaveSingleItem().Reason.ShouldBe("pending");
            (await ParseAsync(world, artifactId)).Events.ShouldBe(1);
        }
        else
        {
            (await ParseAsync(world, artifactId)).Events.ShouldBe(1);
            await CloseCollectionAsync(world, runId);
        }

        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldBe("1|complete|");
        (await UnreadAsync(world, runId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task UnreadReport_Malformed_LeavesTheGapAndALaterReadUploadReplacesIt()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var broken = await UploadReportAsync(world, runId, TruncatedBody);
        await ParseAsync(world, broken);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldContain("artifact_missing");
        var missing = (await UnreadAsync(world, runId)).ShouldHaveSingleItem();
        missing.Reason.ShouldBe("malformed");
        missing.ReplacedBy.ShouldBeNull();
        var first = await RevisionTextAsync(world, runId, 1);

        var good = await UploadReportAsync(world, runId, MappableUploadBody);
        (await ParseAsync(world, good)).Events.ShouldBe(1);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId))[^1].ShouldBe("2|complete|");
        (await RevisionTextAsync(world, runId, 1)).ShouldBe(first);
        var replaced = (await UnreadAsync(world, runId)).ShouldHaveSingleItem();
        replaced.ArtifactId.ShouldBe(broken);
        replaced.ReplacedBy.ShouldBe(good);
    }

    [Fact]
    public async Task UnreadReport_ReplacingReportWithoutTheBrokenOnesCase_IsStillIncompleteThroughMissingResult()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        await PlanSecondCaseAsync(world, runId);
        var broken = await UploadReportAsync(world, runId, TruncatedBody);
        await ParseAsync(world, broken);
        var good = await UploadReportAsync(world, runId, SecondCaseBody);
        (await ParseAsync(world, good)).Events.ShouldBe(1);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await UnreadAsync(world, runId)).ShouldHaveSingleItem().ReplacedBy.ShouldBe(good);
        var revision = (await RevisionsAsync(world, runId)).ShouldHaveSingleItem();
        revision.ShouldContain("incomplete");
        revision.ShouldContain("missing_result");
    }

    [Fact]
    public async Task UnreadReport_LaterReportWithNothingMapped_ReplacesNothing()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var broken = await UploadReportAsync(world, runId, TruncatedBody);
        await ParseAsync(world, broken);
        var empty = await UploadReportAsync(world, runId, NothingMappedBody);
        (await ParseAsync(world, empty)).Events.ShouldBe(0);

        (await UnreadAsync(world, runId)).ShouldHaveSingleItem().ReplacedBy.ShouldBeNull();
    }

    [Fact]
    public async Task UnreadReport_RejectedAfterTheFreeze_WritesANewRevisionWithoutItAndKeepsTheOld()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await UploadReportAsync(world, runId, MappableUploadBody);
        (await ConsumeEnqueuedReportAsync(world, artifactId)).Events.ShouldBe(1);
        await FinishTaskAsync(world, ParseTaskKeys.Report(artifactId));
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeFalse("the artifact check is still open");
        await FinishTaskAsync(world, ParseTaskKeys.Check(artifactId));
        (await ReconcileAsync(world, runId)).ShouldBeTrue();
        var first = await RevisionTextAsync(world, runId, 1);
        first.ShouldContain("complete");

        await RejectArtifactAsync(world, artifactId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId))[^1].ShouldBe("2|incomplete|artifact_missing");
        (await RevisionTextAsync(world, runId, 1)).ShouldBe(first);
        (await UnreadAsync(world, runId)).ShouldHaveSingleItem().Reason.ShouldBe("rejected");
    }

    [Theory]
    [InlineData("dead_letter", "gave_up")]
    [InlineData(null, "skipped")]
    public async Task UnreadReport_ParseThatEndedWithoutResults_IsNamed(string? taskState, string reason)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await UploadReportAsync(world, runId, MappableUploadBody);
        await FinishTaskAsync(world, ParseTaskKeys.Check(artifactId));
        await FinishTaskAsync(world, ParseTaskKeys.Report(artifactId), taskState);

        (await UnreadAsync(world, runId)).ShouldHaveSingleItem().Reason.ShouldBe(reason);
    }

    [Theory]
    [InlineData(null, "application/xml", "1|incomplete|artifact_missing")]
    [InlineData(null, "text/html", "1|complete|")]
    [InlineData("playwright", "application/xml", "1|complete|")]
    [InlineData("playwright", "text/html", "1|complete|")]
    public async Task UnreadReport_BesideGreenEvents_PassesOnlyWhenThereWasNothingToRead(
        string? hint, string mediaType, string revision)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, hint);
        var body = mediaType == XmlType ? MappableUploadBody : PadToCap("<!DOCTYPE html><html><body>r</body></html>");
        var artifactId = await MintAndUploadAsync(world, runId, "raw_report", mediaType, body);
        await CompleteSucceedsAsync(world, artifactId);
        await ParseAsync(world, artifactId);
        await StorePassedAttemptAsync(world, runId);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldBe(revision);
        (await UnreadAsync(world, runId)).Select(report => report.Reason).ShouldBe(
            revision.EndsWith("artifact_missing", StringComparison.Ordinal) ? ["producer_unknown"] : []);
    }

    [Theory]
    [InlineData("pytest-junitxml", false)]
    [InlineData("pytest-junitxml", true)]
    [InlineData("playwright", false)]
    public async Task UnreadReport_ReadAfterTheDeadlineClosedTheRun_WritesARevisionWithoutTheGap(
        string hint, bool nothingMapped)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, hint);
        var artifactId = await UploadReportAsync(world, runId, nothingMapped ? NothingMappedBody : MappableUploadBody);
        await PassDeadlineAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();
        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldContain("artifact_missing");

        await ParseAsync(world, artifactId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        var revisions = await RevisionsAsync(world, runId);
        revisions.Length.ShouldBe(2);
        revisions[^1].ShouldNotContain("artifact_missing");
        (await UnreadAsync(world, runId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task UnreadReport_CheckStillOpenAtTheDeadline_ItsEndWritesARevisionWithoutTheGap()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await UploadReportAsync(world, runId, MappableUploadBody);
        (await ConsumeEnqueuedReportAsync(world, artifactId)).Events.ShouldBe(1);
        await FinishTaskAsync(world, ParseTaskKeys.Report(artifactId));
        await CloseCollectionAsync(world, runId);
        await PassDeadlineAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();
        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldContain("artifact_missing");

        await RunCheckAsync(world, artifactId, new ParseRunSucceeded([], 0, 0, 0));
        await FinishTaskAsync(world, ParseTaskKeys.Check(artifactId));
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId))[^1].ShouldBe("2|complete|");
    }

    [Theory]
    [InlineData("media_type_mismatch", "incomplete|artifact_missing")]
    [InlineData("upload_expired", "complete|")]
    public async Task UnreadReport_RefusedAtCompletion_LeavesTheGapUnlessItNeverArrived(string code, string revision)
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var refused = await MintAndUploadAsync(world, runId, "raw_report", XmlType, MappableUploadBody);
        await _fixture.ExecuteAsync(world.Database,
            $"update public.artifact set state = 'rejected', failure_code = '{code}' where id = '{refused:D}'");
        await StorePassedAttemptAsync(world, runId);
        await CloseCollectionAsync(world, runId);
        (await ReconcileAsync(world, runId)).ShouldBeTrue();

        (await RevisionsAsync(world, runId)).ShouldHaveSingleItem().ShouldBe("1|" + revision);
    }

    [Fact]
    public async Task UnreadReport_RemovedBeforeItWasRead_IsStillUnread()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var artifactId = await UploadReportAsync(world, runId, MappableUploadBody);
        await _fixture.ExecuteAsync(world.Database,
            $"update public.artifact set state = 'pending_delete' where id = '{artifactId:D}'");
        await FinishTaskAsync(world, ParseTaskKeys.Report(artifactId));
        await FinishTaskAsync(world, ParseTaskKeys.Check(artifactId));

        (await UnreadAsync(world, runId)).ShouldHaveSingleItem().Reason.ShouldBe("skipped");
    }

    [Fact]
    public async Task RunReportList_NamesTheUnreadReportAndWhy()
    {
        await using var world = await StartAsync(outOfProcess: true);
        var runId = await SeedRunAsync(world, ProducerKind);
        var broken = await UploadReportAsync(world, runId, TruncatedBody);
        await ParseAsync(world, broken);
        await using var reader = _hosts.WithPrincipal(
            world.Database,
            world.Org,
            world.Project,
            RequestPrincipal.Service(projectScope: null, [Permissions.Run.Read], credentialId: IngestTestWorld.OwnerId),
            _store.Configuration());
        using var client = reader.CreateClient();

        var answer = await client.SendAsync(HttpMethod.Get, $"/v1/runs/{runId:D}/reports", _ => { });

        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var unread = answer.Body.GetProperty("unread").EnumerateArray().ShouldHaveSingleItem();
        unread.GetProperty("raw_report_artifact_id").GetGuid().ShouldBe(broken);
        unread.GetProperty("reason").GetString().ShouldBe("malformed");
        unread.GetProperty("execution_key").GetString().ShouldBe(ExecutionKey);
        unread.GetProperty("replaced_by").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    private async Task<Guid> UploadReportAsync(World world, Guid runId, byte[] body)
    {
        var artifactId = await MintAndUploadAsync(world, runId, "raw_report", XmlType, body);
        await CompleteSucceedsAsync(world, artifactId);

        return artifactId;
    }

    // Collection ends the way a finalize leaves it: the run collecting and its one planned slot closed with nothing
    // declared, because the results of this run come from reports.
    private async Task CloseCollectionAsync(World world, Guid runId)
    {
        await RunStateWalk.MoveAsync(_fixture, world.Database, runId, "collecting");
        await _fixture.ExecuteAsync(
            world.Database,
            "update public.producer_slot set closed_at = now(), declared_last_sequence = 0, declared_count = 0 "
            + $"where org_id = '{world.Org:D}' and run_id = '{runId:D}'");
    }

    // True when the attempt finished; false when it put itself back to wait for a report. The payload is the newest
    // trigger a parse enqueued, as the dispatcher would deliver it; a finalize enqueues the plain one.
    private async Task<bool> ReconcileAsync(World world, Guid runId)
    {
        var token = TestContext.Current.CancellationToken;
        var services = world.Host.Services;
        var invoker = new TaskHandlerAdapter<RunReconcilePayload>(
            ActivatorUtilities.CreateInstance<ReconcileRunTaskHandler>(services));
        var payload = await _fixture.ScalarAsync<string>(world.Database,
            $"select coalesce((select payload::text from public.outbox where task_type = '{RunReconcileContract.OutboxTaskType}' "
            + $"and payload->>'run_id' = '{runId:D}' order by id desc limit 1), '{{\"run_id\": \"{runId:D}\"}}')");

        await using var scope = await services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, token);

        try
        {
            await invoker.InvokeAsync(payload, scope, token);
        }
        catch (TaskDeferredException)
        {
            return false;
        }

        await scope.CommitAsync(token);

        return true;
    }

    private async Task<ParseRawReportOutcome> ParseAsync(World world, Guid artifactId)
    {
        var outcome = await ConsumeEnqueuedReportAsync(world, artifactId);
        await FinishTaskAsync(world, ParseTaskKeys.Report(artifactId));
        await FinishTaskAsync(world, ParseTaskKeys.Check(artifactId));

        return outcome;
    }

    // The queue's view of a task that ran: the outbox row dispatched, and either no task row left (swept) or one in
    // the given state.
    private async Task FinishTaskAsync(World world, string key, string? taskState = null)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org);

        (await scope.ExecuteAsync(
            "update public.outbox set dispatched_at = now() where org_id = @org_id and idempotency_key = @key",
            ("org_id", world.Org), ("key", key))).ShouldBe(1);

        if (taskState is not null)
        {
            (await scope.ExecuteAsync(
                "insert into public.task (id, org_id, queue, task_type, payload, idempotency_key, state) "
                + "values (@id, @org_id, 'probe', 'probe', '{}'::jsonb, @key, @state)",
                ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("key", key), ("state", taskState))).ShouldBe(1);
        }

        await scope.CommitAsync();
    }

    private Task PassDeadlineAsync(World world, Guid runId) =>
        _fixture.ExecuteAsync(world.Database,
            $"update public.run set collection_deadline_at = now() - interval '1 minute' where id = '{runId:D}'");

    private static Task RejectArtifactAsync(World world, Guid artifactId) =>
        RunCheckAsync(world, artifactId, new ParseRunFailed(ParseRunFailureKind.WallClockExceeded, null, 0, 0));

    private static async Task RunCheckAsync(World world, Guid artifactId, ParseRunResult result)
    {
        var token = TestContext.Current.CancellationToken;
        var services = world.Host.Services;
        var handler = new ParseArtifactTaskHandler(
            services.GetRequiredService<ITenantDbContextFactory<EvidenceDbContext>>(),
            services.GetRequiredService<IObjectStorage>(),
            new StubRunner(result),
            services.GetRequiredService<IOutboxWriter>(),
            services.GetRequiredService<IOptions<IngestionLimits>>(),
            NullLogger<ParseArtifactTaskHandler>.Instance);

        await using var scope = await services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, world.Project, cancellationToken: token);
        await new TaskHandlerAdapter<ParseArtifactPayload>(handler)
            .InvokeAsync(JsonSerializer.Serialize(new { artifact_id = artifactId }), scope, token);
        await scope.CommitAsync(token);
    }

    private async Task PlanSecondCaseAsync(World world, Guid runId)
    {
        var caseId = Guid.CreateVersion7();
        var revisionId = Guid.CreateVersion7();
        var hash = "sha256:" + new string('e', 64);
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org);

        await scope.ExecuteAsync(
            "insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit) "
            + "values (@id, @org_id, @project_id, @annotation_id, 'second', 'playwright', 'abcdef0')",
            ("id", caseId), ("org_id", world.Org), ("project_id", world.Project), ("annotation_id", Guid.CreateVersion7()));
        await scope.ExecuteAsync(
            "insert into public.test_revision (id, org_id, case_id, revision_hash, commit_sha, file_path, framework, content_sha256, assertion_hash) "
            + "values (@id, @org_id, @case_id, @hash, 'abcdef0', 'b', 'playwright', @hash, @hash)",
            ("id", revisionId), ("org_id", world.Org), ("case_id", caseId), ("hash", hash));
        (await scope.ExecuteAsync(
            "insert into public.planned_execution (id, org_id, run_id, execution_key, case_revision_id, variant_hash, target_env, shard_id, required) "
            + "values (@id, @org_id, @run_id, @execution_key, @case_revision_id, @variant_hash, 'staging', 'shard-1', true)",
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", runId),
            ("execution_key", new string('b', 64)), ("case_revision_id", revisionId), ("variant_hash", hash))).ShouldBe(1);

        await scope.CommitAsync();
    }

    private async Task StorePassedAttemptAsync(World world, Guid runId)
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(world.Database), world.Org);

        (await scope.ExecuteAsync(
            "insert into public.case_attempt (id, org_id, run_id, execution_key, case_id, attempt_no, raw_status, normalized_status) "
            + "select @id, p.org_id, p.run_id, p.execution_key, t.case_id, 1, 'passed', 'passed' "
            + "from public.planned_execution p "
            + "join public.test_revision t on t.org_id = p.org_id and t.id = p.case_revision_id "
            + "where p.org_id = @org_id and p.run_id = @run_id",
            ("id", Guid.CreateVersion7()), ("org_id", world.Org), ("run_id", runId))).ShouldBe(1);

        await scope.CommitAsync();
    }

    private Task<string[]> RevisionsAsync(World world, Guid runId) =>
        _fixture.ScalarAsync<string[]>(world.Database,
            "select coalesce(array_agg(revision_no || '|' || completeness || '|' || array_to_string(missing, ',') "
            + $"order by revision_no), '{{}}') from public.evidence_revision where run_id = '{runId:D}'");

    private Task<string> RevisionTextAsync(World world, Guid runId, int revision) =>
        _fixture.ScalarAsync<string>(world.Database,
            "select row_to_json(e)::text from public.evidence_revision e "
            + $"where run_id = '{runId:D}' and revision_no = {revision}");

    private static async Task<IReadOnlyList<UnreadReport>> UnreadAsync(World world, Guid runId)
    {
        var token = TestContext.Current.CancellationToken;
        await using var services = world.Host.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, token);

        return await UnreadReports.ReadAsync(
            services.ServiceProvider.GetRequiredService<ITenantDb>(), world.Org, null, runId, token);
    }

    private sealed class StubRunner(ParseRunResult result) : IParseRunner
    {
        public Task<ParseRunResult> RunAsync(ParseRunRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }
}
