using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Application;
using Evidgate.Modules.Evidence.Application.Reports;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// A change to a finished run's files after its first revision appends one new revision and leaves the decided one, its
/// evaluation and the files it counted as they were.
/// </summary>
public sealed partial class ReconcileRunTests
{
    private const long UploadedBytes = 12;

    [Fact]
    public async Task LateUpload_OnAFinishedRun_IsNamedByTheNextRevisionOnly()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        var counted = await SeedFileAsync(world, "trace", "ready");
        var runId = (await StartIncompleteRunAsync(world)).RunId;
        var evaluation = await SeedEvaluationAsync(world, runId);
        var first = await DecidedEvidenceAsync(world, runId, evaluation, counted);
        var firstHash = (await RevisionSummaryAsync(world, runId)).ArtifactSetHash;
        await OpenLateWindowAsync(world, runId);
        var late = await SeedFileAsync(world, "screenshot", "uploaded");

        await InTenantAsync(world, services => CompleteUploadAsync(services, late));
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);

        (await RevisionCountAsync(world)).ShouldBe(2);
        (await RevisionSummaryAsync(world, runId)).ArtifactSetHash.ShouldNotBe(firstHash);
        (await AttemptLinkedAsync(world, late)).ShouldBeTrue("revision two resolved the file it counts");
        (await DecidedEvidenceAsync(world, runId, evaluation, counted)).ShouldBe(first);
    }

    [Fact]
    public async Task LateUpload_InsideTheLateWindow_IsEvaluatedOnItsOwnRevision()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        await StartEvaluatedIncompleteRunAsync(world);
        var first = await LiveEvaluationSnapshotAsync(world, revision: 1);
        var late = await SeedFileAsync(world, "trace", "uploaded");

        await InTenantAsync(world, services => CompleteUploadAsync(services, late));
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);
        await DispatchFrozenEvaluationsAsync(world, expectedDone: 2);

        (await RevisionCountAsync(world)).ShouldBe(2);
        (await EvaluationRowsAsync(world)).ShouldBe(2);
        (await LiveEvaluationSnapshotAsync(world, revision: 2)).ShouldNotBe(first);
        (await LiveEvaluationSnapshotAsync(world, revision: 1)).ShouldBe(first);
    }

    [Fact]
    public async Task LateUpload_AfterTheLateWindow_StoresTheFileAndEntersNoRevision()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        var runId = (await StartIncompleteRunAsync(world)).RunId;
        await CloseLateWindowAsync(world, runId);
        var late = await SeedFileAsync(world, "screenshot", "uploaded");
        var report = await SeedFileAsync(world, "raw_report", "uploaded");

        await InTenantAsync(world, async services =>
        {
            await CompleteUploadAsync(services, late);
            await _fixture.ExecuteAsync(
                world.Database,
                "update public.artifact set state = 'rejected', failure_code = 'media_type_mismatch' "
                + $"where id = '{report}'");
            await LateArtifactTrigger.EnqueueAsync(
                services.GetRequiredService<IOutboxWriter>(), runId, report, withdrawn: false, Token);
        });
        await DispatchAndReconcileAsync(world, expectedReconciles: 2);

        (await world.ScalarAsync<string>($"select state from public.artifact where id = '{late}'")).ShouldBe("ready");
        (await RevisionCountAsync(world)).ShouldBe(1);
        (await AttemptLinkedAsync(world, late)).ShouldBeFalse("no revision counts a file requested after the window");
        await InTenantAsync(world, async services =>
        {
            var db = services.GetRequiredService<ITenantDb>();
            (await UnreadReports.ReadAsync(db, world.Org, null, runId, countedOnly: false, Token))
                .Select(unread => unread.ArtifactId).ShouldBe([report], "the report list still names the upload");
            (await UnreadReports.ReadAsync(db, world.Org, null, runId, countedOnly: true, Token)).ShouldBeEmpty();
        });
    }

    [Fact]
    public async Task LateTrigger_AFileRequestedBeforeAForcedCloseAfterTheWindow_StaysCounted()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        await _fixture.ExecuteAsync(
            world.Database,
            "update public.run set late_window_minutes = 0, "
            + $"collection_deadline_at = now() - interval '1 minute' where id = '{world.RunId}'");
        var report = await SeedFileAsync(world, "raw_report", "uploaded");
        await _fixture.ExecuteAsync(
            world.Database,
            "update public.artifact set state = 'rejected', failure_code = 'media_type_mismatch' "
            + $"where id = '{report}'");
        var runId = (await StartIncompleteRunAsync(world)).RunId;

        await InTenantAsync(world, services => LateArtifactTrigger.EnqueueAsync(
            services.GetRequiredService<IOutboxWriter>(), runId, report, withdrawn: false, Token));
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);

        (await RevisionCountAsync(world)).ShouldBe(1, "the report the first revision named is still missing");
    }

    [Fact]
    public async Task CountedFileWithdrawn_OnAFinishedRun_AppendsARevisionWithoutIt()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        var counted = await SeedFileAsync(world, "trace", "ready");
        var runId = (await StartIncompleteRunAsync(world)).RunId;
        var evaluation = await SeedEvaluationAsync(world, runId);
        var first = await DecidedEvidenceAsync(world, runId, evaluation, counted);
        var firstHash = (await RevisionSummaryAsync(world, runId)).ArtifactSetHash;
        await OpenLateWindowAsync(world, runId);

        await InTenantAsync(world, async services =>
        {
            await _fixture.ExecuteAsync(
                world.Database,
                $"update public.artifact set state = 'rejected', failure_code = 'object_missing' where id = '{counted}'");
            await LateArtifactTrigger.EnqueueAsync(
                services.GetRequiredService<IOutboxWriter>(), runId, counted, withdrawn: true, Token);
        });
        await DispatchAndReconcileAsync(world, expectedReconciles: 1);

        (await RevisionCountAsync(world)).ShouldBe(2);
        (await RevisionSummaryAsync(world, runId)).ArtifactSetHash.ShouldNotBe(firstHash);
        (await DecidedEvidenceAsync(world, runId, evaluation, counted)).ShouldBe(first);
    }

    [Fact]
    public async Task TwoFreezes_OfOneRunAtTheSameMoment_AppendOneRevision()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        var runId = (await StartIncompleteRunAsync(world)).RunId;
        await OpenLateWindowAsync(world, runId);
        await SeedFileAsync(world, "trace", "ready");

        await using (var holder = world.Host.Services.CreateAsyncScope())
        {
            await using var held = await holder.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
                .BeginAsync(world.Org, null, false, Token);
            await LateFreezeAsync(holder.ServiceProvider, runId);
            Task second;
            using (ExecutionContext.SuppressFlow())
            {
                second = Task.Run(() => ReconcileAndFinishOnHostAsync(world, runId, lateTrigger: true), Token);
            }

            await WaitForLockWaiterAsync(world, second);
            await held.CommitAsync(Token);
            await second;
        }

        (await RevisionCountAsync(world)).ShouldBe(2);
    }

    [Fact]
    public async Task Freeze_WhileALateCompletionIsUncommitted_DoesNotWaitAndTheFileGetsTheNextRevision()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        var runId = (await StartIncompleteRunAsync(world)).RunId;
        await OpenLateWindowAsync(world, runId);
        var late = await SeedFileAsync(world, "trace", "uploaded");

        await using (var holder = world.Host.Services.CreateAsyncScope())
        {
            await using var held = await holder.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
                .BeginAsync(world.Org, null, false, Token);
            await CompleteUploadAsync(holder.ServiceProvider, late);
            Task freeze;
            using (ExecutionContext.SuppressFlow())
            {
                freeze = Task.Run(() => ReconcileAndFinishOnHostAsync(world, runId, lateTrigger: true), Token);
            }

            await freeze.WaitAsync(TimeSpan.FromSeconds(30), Token);
            (await RevisionCountAsync(world)).ShouldBe(1);
            await held.CommitAsync(Token);
        }

        await DispatchAndReconcileAsync(world, expectedReconciles: 1);

        (await RevisionCountAsync(world)).ShouldBe(2);
    }

    [Fact]
    public async Task LateCompletion_WhileAFreezeIsUncommitted_DoesNotWaitAndEachChangeGetsOneRevision()
    {
        await using var database = await _fixture.CreateDedicatedDatabaseAsync();
        await using var world = await StartWithQueueAsync(attemptsSkip: 1, database: database.Name);
        var runId = (await StartIncompleteRunAsync(world)).RunId;
        await OpenLateWindowAsync(world, runId);
        await SeedFileAsync(world, "trace", "ready");
        var late = await SeedFileAsync(world, "screenshot", "uploaded");

        await using (var holder = world.Host.Services.CreateAsyncScope())
        {
            await using var held = await holder.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
                .BeginAsync(world.Org, null, false, Token);
            await LateFreezeAsync(holder.ServiceProvider, runId);
            Task completion;
            using (ExecutionContext.SuppressFlow())
            {
                completion = Task.Run(() => InTenantAsync(world, services => CompleteUploadAsync(services, late)), Token);
            }

            await completion.WaitAsync(TimeSpan.FromSeconds(30), Token);
            await held.CommitAsync(Token);
        }

        await DispatchAndReconcileAsync(world, expectedReconciles: 1);

        (await RevisionCountAsync(world)).ShouldBe(3);
    }

    /// <summary>One late reconcile and its revision inside the scope the caller holds open.</summary>
    private static async Task LateFreezeAsync(IServiceProvider services, Guid runId)
    {
        var outcome = await services.GetRequiredService<IRunReconciler>().ReconcileAsync(runId, true, false, Token);
        await services.GetRequiredService<IReconcileFinisher>()
            .FinishAsync(runId, outcome.Comparison.ShouldNotBeNull(), Settlement(outcome), Token);
    }

    private static async Task InTenantAsync(IngestTestWorld world, Func<IServiceProvider, Task> work)
    {
        await using var services = world.Host.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(world.Org, null, false, Token);
        await work(services.ServiceProvider);
        await scope.CommitAsync(Token);
    }

    /// <summary>The production completion of an uploaded file, past the storage verification.</summary>
    private static async Task CompleteUploadAsync(IServiceProvider services, Guid artifactId)
    {
        var commit = await services.GetRequiredService<ArtifactCompletionWriter>().WriteAsync(
            new ArtifactCompletionWrite(
                artifactId,
                ArtifactCompletionVerdict.Accept(UploadedBytes),
                ArtifactCompletionRow.RunBound,
                IngestTestWorld.OwnerId),
            Token);
        commit.Result.IsSuccess.ShouldBeTrue();
    }

    private async Task<Guid> SeedFileAsync(IngestTestWorld world, string kind, string state)
    {
        var id = Guid.CreateVersion7();
        var executionKey = world.Plan.Executions[0].ExecutionKey;
        var key = $"org/{world.Org}/project/{world.Project}/run/{world.RunId}/attempt/{executionKey}/1/{id}";

        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.artifact (id, org_id, project_id, run_id, execution_key, attempt_no, kind, object_key, "
            + "media_type, bytes, checksum, sensitivity, scan_state, state, owner_credential_id) "
            + $"values ('{id}', '{world.Org}', '{world.Project}', '{world.RunId}', '{executionKey}', 1, '{kind}', "
            + $"'{key}', 'application/zip', {UploadedBytes}, 'sha256:' || repeat('b', 64), 'normal', 'pending', "
            + $"'{state}', '{IngestTestWorld.OwnerId}')");

        return id;
    }

    private async Task<Guid> SeedEvaluationAsync(IngestTestWorld world, Guid runId)
    {
        var policy = await SeedPinnedPolicyBodyAsync(world, runId, "{}");
        var id = Guid.CreateVersion7();

        await _fixture.ExecuteAsync(
            world.Database,
            "insert into public.evaluation (id, org_id, run_id, evidence_revision, policy_revision_id, policy_hash, "
            + "manifest_hash, completeness, outcome, decision, evaluator_version, mode, exceptions_hash, exceptions_as_of) "
            + $"select '{id}', '{world.Org}', '{runId}', 1, p.id, p.hash, 'sha256:' || repeat('e', 64), 'incomplete', "
            + "'no_results', 'INCONCLUSIVE', 'seeded', 'live', 'sha256:' || repeat('f', 64), now() "
            + $"from public.policy_revision p where p.id = '{policy}'");

        return id;
    }

    /// <summary>Revision one, the evaluation of it, and what it read of the file it counted.</summary>
    private static Task<string> DecidedEvidenceAsync(IngestTestWorld world, Guid runId, Guid evaluation, Guid artifact) =>
        world.ScalarAsync<string>(
            "select to_jsonb(er)::text || to_jsonb(e)::text || concat_ws('|', a.checksum, a.object_key, a.bytes, a.attempt_id) "
            + "from public.evidence_revision er, public.evaluation e, public.artifact a "
            + $"where er.run_id = '{runId}' and er.revision_no = 1 and e.id = '{evaluation}' and a.id = '{artifact}'");

    private static Task<bool> AttemptLinkedAsync(IngestTestWorld world, Guid artifact) =>
        world.ScalarAsync<bool>($"select attempt_id is not null from public.artifact where id = '{artifact}'");

    private async Task WaitForLockWaiterAsync(IngestTestWorld world, Task blocked)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline && !blocked.IsCompleted)
        {
            var waiting = await _fixture.ScalarAsync<long>(
                world.Database,
                "select count(*) from pg_stat_activity where datname = current_database() and wait_event_type = 'Lock'");
            if (waiting >= 1)
            {
                return;
            }

            await Task.Delay(25, Token);
        }

        throw new InvalidOperationException("the second freeze never waited for the first one");
    }
}
