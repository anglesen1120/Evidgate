using System.Text.Json;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Endpoints;
using Evidgate.Modules.Evidence.Infrastructure.Parsing.Runner;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// What one completion asks the writer to commit: the artifact, the verdict the verifier derived, the caller's
/// identity and which row shape the route may touch. A producer completion addresses run-bound rows; an
/// authoring-input completion addresses run-less requirement rows; a manual-result completion addresses the
/// run-less file of one run case; a script-file completion addresses the page file of one generated script. Only the
/// owning member (or, for a script file, the owning API token) may complete such a row.
/// </summary>
/// <param name="ArtifactId">The artifact the route addressed.</param>
/// <param name="Verdict">The server-derived storage verdict.</param>
/// <param name="Row">The one row shape the route may touch.</param>
/// <param name="CallerIdentity">The ingest-token id (producer) or <c>user:&lt;userId&gt;</c> (member rows); null when the caller has none.</param>
/// <param name="RouteProjectId">The project the route names, when it names one; the row must belong to it.</param>
/// <param name="ManualRunId">The manual run the route names; a manual-result row must belong to it.</param>
/// <param name="ManualRunCaseId">The run case of that run the file must belong to.</param>
/// <param name="Holder">The job-lease holder, when the caller is an agent or a hosted worker; null otherwise.</param>
/// <param name="GeneratedScriptId">The script the route names; a page file must belong to it.</param>
internal sealed record ArtifactCompletionWrite(
    Guid ArtifactId,
    ArtifactCompletionVerdict Verdict,
    ArtifactCompletionRow Row,
    string? CallerIdentity,
    Guid? RouteProjectId = null,
    Guid? ManualRunId = null,
    Guid? ManualRunCaseId = null,
    JobHolder? Holder = null,
    Guid? GeneratedScriptId = null);

/// <summary>
/// The outcome of one completion commit: the answer to render and whether the row already held a stored outcome
/// (a replay, or the loser of two concurrent completions), so the caller can suppress a second audit entry.
/// </summary>
/// <param name="Result">The answer.</param>
/// <param name="Replay">True when the row already held its outcome before this call wrote anything.</param>
internal sealed record ArtifactCompletionCommit(Result<CompleteResponse> Result, bool Replay);

/// <summary>
/// The one writer of a completion verdict (T86 step 5), shared by the producer route and the authoring input route
/// so both commit the same transitions, the same outbox rows and the same project guard. Inside the tenant
/// transaction it reads the row once, guards its shape, state and project, writes the outcome and — for a verified
/// object — the outbox rows (the scan, the staging delete and either the parse rows of a raw report, when
/// out-of-process parsing is on, or the run's late reconcile), in one commit (C7). A row that already holds
/// <c>ready</c>/<c>rejected</c> is returned unchanged: a fresh key on a completed artifact is a no-op, never a
/// second scan, a second staging delete or a second parse. The staging object is deleted only by the
/// <see cref="ArtifactStagingDeleteTaskHandler"/>, after this transaction commits, and the parse runs only in the
/// Worker.
/// </summary>
/// <remarks>
/// The version column is the concurrency token (migration 0028's trigger owns the increment) and the artifact
/// update is written FIRST, so a completion that raced another one blocks on the winner's row lock and then
/// updates no row: it re-reads the committed outcome and answers it — the same stored-state no-op a replay
/// answers — instead of overwriting the winner, and the outbox inserts below can never produce a second scan or a
/// 23505. No storage call happens here: <c>HEAD</c> and the copy ran before the transaction opened (00 §5.7 P5).
/// </remarks>
internal sealed class ArtifactCompletionWriter(
    ITenantDbContextFactory<EvidenceDbContext> contexts,
    IOutboxWriter outbox,
    ITenantDb db,
    IOptions<ParseRunnerOptions> parseOptions,
    IRawReportProducerKindReader producerKinds,
    ITenantScopeAccessor scopes,
    IAgentJobAccess jobs,
    IGeneratedScriptEvidenceTargets scripts)
{
    /// <summary>The outbox aggregate the rows belong to (00 §5.3).</summary>
    private const string AggregateType = "artifact";

    /// <summary>The <c>project.status</c> that refuses a completion (migration 0005, 06.4.4 AC2).</summary>
    private const string ProjectDeleted = "deleted";

    /// <summary>
    /// The project's status for one artifact's <c>project_id</c>, read on this command's tenant scope (RLS applies,
    /// C3). The verifier checked the project before its storage calls and before this transaction opened, so the
    /// writer re-reads it here — the same guard, at commit time — so a project that flips to <c>deleted</c> in
    /// between cannot commit <c>ready</c> bytes and outbox rows.
    /// </summary>
    private const string ProjectStatusSql = "select status from public.project where id = @project_id";

    /// <summary>The planned shard of one execution key of a run; no row means the key is not planned.</summary>
    private const string PlannedShardSql =
        "select shard_id from public.planned_execution where org_id = @org_id and run_id = @run_id and execution_key = @execution_key";

    /// <summary>Commits one completion verdict inside the caller's tenant transaction.</summary>
    /// <param name="write">The artifact, verdict, caller identity and row shape to commit.</param>
    /// <param name="cancellationToken">Cancels the reads and the statements.</param>
    /// <returns>The answer and whether the row already held its outcome.</returns>
    public async ValueTask<ArtifactCompletionCommit> WriteAsync(
        ArtifactCompletionWrite write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);

        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Evidence, nameof(ArtifactCompletionWriter));

        await using var context = contexts.Create();

        var admitted = await AdmitAsync(context, write, cancellationToken).ConfigureAwait(false);
        if (!admitted.IsSuccess)
        {
            return new ArtifactCompletionCommit(Result.Failure<CompleteResponse>(admitted.Error!), Replay: false);
        }

        var row = admitted.Value!;

        if (IsStored(row.State))
        {
            // A replay of a completed artifact changes nothing: the caller answers the stored outcome and knows it
            // was a replay, so it can suppress a second `artifact.complete` entry instead of recording a new one.
            return new ArtifactCompletionCommit(Result.Success(Respond(row)), Replay: true);
        }

        return await CommitAsync(context, write, row, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The row read and the ownership/shape admission: for an agent the job of the row's run and planned shard is
    /// shared with its lease before anything is replayed or written, so a stale lease answers 409 here.
    /// </summary>
    private async ValueTask<Result<Artifact>> AdmitAsync(
        EvidenceDbContext context,
        ArtifactCompletionWrite write,
        CancellationToken cancellationToken)
    {
        // One row read in the command's tenant scope (P3); RLS and the route's project filter make another tenant's
        // row and another project's row unreachable here. A route that names its project filters by it here, so a
        // sibling project's artifact id answers the same 404 as an unknown one.
        var rows = context.Artifacts.Where(artifact => artifact.Id == write.ArtifactId);
        if (write.RouteProjectId is { } routeProject)
        {
            rows = rows.Where(artifact => artifact.ProjectId == routeProject);
        }

        var row = await rows.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        if (write.Holder is { } holder)
        {
            return await AdmitAgentAsync(row, holder, cancellationToken).ConfigureAwait(false);
        }

        // The verifier already refused another token or member, another row shape and another project; the row is
        // re-checked here because the verdict was derived before this transaction and a command can reach the
        // handler without passing the endpoint.
        if (row is null
            || !ArtifactRow.Matches(row.RunId, row.ManualRunCaseId, row.GeneratedScriptId, write.Row)
            || (write.Row == ArtifactCompletionRow.ManualResult
                && (row.ManualRunId != write.ManualRunId || row.ManualRunCaseId != write.ManualRunCaseId))
            || (write.Row == ArtifactCompletionRow.GeneratedScript && row.GeneratedScriptId != write.GeneratedScriptId)
            || !ArtifactRow.Owned(write.Row, row.OwnerCredentialId, write.CallerIdentity))
        {
            return Result.Failure<Artifact>(EvidenceErrors.ArtifactNotFound);
        }

        return Result.Success(row);
    }

    /// <summary>
    /// The agent's admission: a run-bound row it minted (strict owner, never an ownerless row), the job of the row's
    /// run and planned shard it holds or held, then that job's share lock and its re-read live lease. A row that is
    /// not this identity's own, a job it never held and a stale lease all answer before the stored outcome replay.
    /// </summary>
    private async ValueTask<Result<Artifact>> AdmitAgentAsync(
        Artifact? row,
        JobHolder holder,
        CancellationToken cancellationToken)
    {
        if (row is null
            || !ArtifactRow.Matches(
                row.RunId, row.ManualRunCaseId, row.GeneratedScriptId, ArtifactCompletionRow.RunBound)
            || row.RunId is not { } runId
            || string.IsNullOrEmpty(row.ExecutionKey)
            || !string.Equals(row.OwnerCredentialId, holder.CredentialId.ToString("D"), StringComparison.Ordinal))
        {
            return Result.Failure<Artifact>(AgentJobErrors.NotFound);
        }

        // The row's planned shard is the job's shard: an execution key with no planned shard has no job.
        var shard = await db
            .ScalarAsync<string>(
                PlannedShardSql,
                new { org_id = scopes.Require().OrgId, run_id = runId, execution_key = row.ExecutionKey },
                cancellationToken)
            .ConfigureAwait(false);
        if (shard is null)
        {
            return Result.Failure<Artifact>(AgentJobErrors.NotFound);
        }

        var job = await jobs.FindByShardAsync(holder, runId, shard, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return Result.Failure<Artifact>(AgentJobErrors.NotFound);
        }

        // Lock order: the job row, then its lease re-read after the share lock (IAgentJobAccess.LockAsync); a claim
        // takes the job exclusively, so the lease cannot be superseded before this transaction commits.
        var locked = await jobs.LockAsync(holder, runId, job.JobId, cancellationToken).ConfigureAwait(false);
        if (locked is null)
        {
            return Result.Failure<Artifact>(AgentJobErrors.NotFound);
        }

        if (locked.LiveEpoch is null)
        {
            return Result.Failure<Artifact>(AgentJobErrors.StaleLease);
        }

        return locked.ProjectId == row.ProjectId
            ? Result.Success(row)
            : Result.Failure<Artifact>(AgentJobErrors.NotFound);
    }

    /// <summary>The commit-time guards, the outcome update and the outbox rows of one completion.</summary>
    private async ValueTask<ArtifactCompletionCommit> CommitAsync(
        EvidenceDbContext context,
        ArtifactCompletionWrite write,
        Artifact row,
        CancellationToken cancellationToken)
    {
        if (await RefusalAsync(row, cancellationToken).ConfigureAwait(false) is { } refusal)
        {
            return new ArtifactCompletionCommit(Result.Failure<CompleteResponse>(refusal), Replay: false);
        }

        // A completable row is only ever rejected with a reason: the verifier derives the code from the object it
        // checked. The null-code shape of a verdict belongs to an already-rejected row, which returns above.
        var next = write.Verdict.Verified
            ? row.MarkReady(write.Verdict.VerifiedBytes)
            : row.MarkRejected(write.Verdict.FailureCode!);

        context.Entry(row).CurrentValues.SetValues(next);

        // The artifact UPDATE goes FIRST, before the outbox inserts: it takes the row lock the version token
        // guards, so a concurrent completion of the same artifact blocks here and — once this transaction
        // commits — its own update matches no row instead of racing the outbox inserts below into a 23505
        // (T19/T86: one scan and one staging-delete row per artifact, never two).
        if (await TrySaveAsync(context, write.ArtifactId, cancellationToken).ConfigureAwait(false) is { } saved)
        {
            return saved;
        }

        // The committed verdict is the only place a refusal becomes countable: a replay returns above, and a
        // concurrency loser is counted by the writer whose rejection actually committed. The measurement waits
        // for the commit this handler does not own, so a rolled-back attempt records nothing.
        if (!write.Verdict.Verified)
        {
            var failureCode = write.Verdict.FailureCode;
            scopes.Require().AfterCommit(() => EvidgateTelemetry.RecordArtifactFailure("upload", failureCode));

            // The run may be decided already; the new revision names this report unread.
            if (row.RunId is { } runId && string.Equals(row.Kind, ArtifactKind.RawReport, StringComparison.Ordinal))
            {
                await LateArtifactTrigger.EnqueueAsync(outbox, runId, row.Id, withdrawn: false, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else if (await TryEnqueueAsync(row, cancellationToken).ConfigureAwait(false) is { } enqueueFailure)
        {
            return enqueueFailure;
        }

        return new ArtifactCompletionCommit(Result.Success(Respond(next)), Replay: false);
    }

    /// <summary>
    /// The guards the verifier applied before its storage calls, re-applied here at commit time: a project that
    /// flipped to <c>deleted</c>, or a script retired, between the verifier and this transaction must not commit
    /// <c>ready</c> bytes and outbox rows. A stored outcome is never re-guarded, so only a still-pending artifact is
    /// refused, with the same 409 the verifier answers.
    /// </summary>
    private async ValueTask<Error?> RefusalAsync(Artifact row, CancellationToken cancellationToken)
    {
        var projectStatus = await db
            .ScalarAsync<string>(ProjectStatusSql, new { project_id = row.ProjectId }, cancellationToken)
            .ConfigureAwait(false);

        if (projectStatus is null || string.Equals(projectStatus, ProjectDeleted, StringComparison.Ordinal))
        {
            return EvidenceErrors.ProjectDeleting;
        }

        if (!IsCompletable(row.State))
        {
            return EvidenceErrors.ArtifactStateConflict;
        }

        return row.GeneratedScriptId is { } scriptId
            && await scripts.FindAsync(scopes.Require().OrgId, scriptId, cancellationToken).ConfigureAwait(false)
                is { Retired: true }
                ? EvidenceErrors.ScriptRetired
                : null;
    }

    /// <summary>Saves the outcome update; the concurrency loser or an illegal-transition refusal becomes a commit.</summary>
    private static async ValueTask<ArtifactCompletionCommit?> TrySaveAsync(
        EvidenceDbContext context,
        Guid artifactId,
        CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another completion committed between the read above and this update; the version token is the
            // guard, and that completion is the winner. This request is the loser and answers the stored outcome
            // (the idempotent no-op of AC5) instead of overwriting it — never a 500.
            var loser = await LoserAsync(context, artifactId, cancellationToken).ConfigureAwait(false);
            return new ArtifactCompletionCommit(loser, Replay: true);
        }
        catch (DbUpdateException exception) when (ArtifactTransitionFault.IsIllegalTransition(exception))
        {
            // A writer the version token could not see (a sweeper or an operator statement) moved the row to a state
            // this completion may not leave: the trigger refused the move. The transaction is aborted, so the stored
            // outcome cannot be re-read; the contract's 409 answers it, never a 500.
            return new ArtifactCompletionCommit(
                Result.Failure<CompleteResponse>(EvidenceErrors.ArtifactStateConflict), Replay: false);
        }
    }

    /// <summary>Enqueues the outbox rows of a verified object, turning a defensive 23505 into the 409 commit.</summary>
    private async ValueTask<ArtifactCompletionCommit?> TryEnqueueAsync(Artifact row, CancellationToken cancellationToken)
    {
        try
        {
            await EnqueueAsync(row, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            // Defensive (T19): the outbox idempotency keys are per artifact (`outbox_org_idem_uq`, 0006), so
            // a completion that slipped past the row lock cannot enqueue a second scan or staging delete. The
            // 23505 has aborted this transaction, so the stored outcome cannot be re-read here: the request is
            // the loser and answers the same 409 the version guard produces, never a 500.
            return new ArtifactCompletionCommit(
                Result.Failure<CompleteResponse>(EvidenceErrors.ArtifactStateConflict), Replay: false);
        }
    }

    /// <summary>
    /// The loser of a concurrent completion (T19/T86): the version token made this transaction's artifact update
    /// touch no row, so the winner's outcome is committed. It is re-read in this same scope — the tenant scope is
    /// READ COMMITTED, so the winner's commit is visible — and answered verbatim, the same stored-state no-op a
    /// replay answers (AC5). Only a row that is somehow no outcome (vanished, or still neither <c>ready</c> nor
    /// <c>rejected</c>) falls back to the 409 the contract names.
    /// </summary>
    /// <param name="context">This command's write model, whose transaction is still open and uncommitted.</param>
    /// <param name="artifactId">The artifact the route addressed.</param>
    /// <param name="cancellationToken">Cancels the re-read.</param>
    private static async Task<Result<CompleteResponse>> LoserAsync(
        EvidenceDbContext context,
        Guid artifactId,
        CancellationToken cancellationToken)
    {
        var stored = await context.Artifacts
            .AsNoTracking()
            .SingleOrDefaultAsync(artifact => artifact.Id == artifactId, cancellationToken)
            .ConfigureAwait(false);

        return stored is not null && IsStored(stored.State)
            ? Result.Success(Respond(stored))
            : Result.Failure<CompleteResponse>(EvidenceErrors.ArtifactStateConflict);
    }

    /// <summary>True when the row already holds an outcome a later <c>complete</c> returns unchanged (AC5).</summary>
    private static bool IsStored(string? state) =>
        string.Equals(state, ArtifactState.Ready, StringComparison.Ordinal)
        || string.Equals(state, ArtifactState.Rejected, StringComparison.Ordinal);

    /// <summary>True when the row may still be completed (<c>pending_upload</c> or <c>uploaded</c>).</summary>
    private static bool IsCompletable(string? state) =>
        string.Equals(state, ArtifactState.PendingUpload, StringComparison.Ordinal)
        || string.Equals(state, ArtifactState.Uploaded, StringComparison.Ordinal);

    /// <summary>
    /// The 200 body of the stored outcome: a <c>ready</c> artifact reports the size it was verified with and the
    /// pending scan, a rejected one its reason and no size — nothing was verified — and neither carries a key.
    /// </summary>
    private static CompleteResponse Respond(Artifact artifact) =>
        string.Equals(artifact.State, ArtifactState.Ready, StringComparison.Ordinal)
            ? new CompleteResponse(artifact.Id, ArtifactState.Ready, artifact.Bytes, artifact.ScanState, null)
            : new CompleteResponse(artifact.Id, ArtifactState.Rejected, null, null, artifact.FailureCode);

    /// <summary>
    /// The outbox rows of 06.1.2 §5 (AC4) and 06.3.6-T1.4, written on this scope's connection and transaction so they
    /// commit with the state change or not at all (C7). The idempotency keys are per artifact, so a second commit
    /// cannot enqueue a second scan, a second delete or a second parse; the staging key is derived, never read from
    /// the row (T1 decision 7). The parse row is written only when out-of-process parsing is composed and only for
    /// <c>raw_report</c>, the one kind with a parse arm: with the flag off nothing extra is scheduled, which is the
    /// in-process rollback 06.3.6 §11 names, and the other kinds are never parsed.
    /// </summary>
    /// <param name="artifact">The row that just became <c>ready</c>.</param>
    /// <param name="cancellationToken">Cancels the statements.</param>
    private async Task EnqueueAsync(Artifact artifact, CancellationToken cancellationToken)
    {
        var stagingKey = ArtifactKeyMinter.StagingKey(artifact.OrgId, artifact.Id);

        await ArtifactSecretScanQueue.EnqueueAsync(outbox, artifact.Id, cancellationToken).ConfigureAwait(false);

        await outbox.EnqueueAsync(
            EvidenceTaskTypes.StagingDelete,
            JsonSerializer.Serialize(new { artifact_id = artifact.Id, staging_key = stagingKey }),
            AggregateType,
            artifact.Id,
            $"evidence:artifact:{artifact.Id:D}:staging_delete",
            cancellationToken).ConfigureAwait(false);

        if (parseOptions.Value.OutOfProcess
            && string.Equals(artifact.Kind, ArtifactKind.RawReport, StringComparison.Ordinal))
        {
            await outbox.EnqueueAsync(
                EvidenceTaskTypes.Parse,
                JsonSerializer.Serialize(new { artifact_id = artifact.Id }),
                AggregateType,
                artifact.Id,
                ParseTaskKeys.Check(artifact.Id),
                cancellationToken).ConfigureAwait(false);

            await EnqueueReportParseAsync(artifact, cancellationToken).ConfigureAwait(false);
        }
        else if (artifact.RunId is { } runId)
        {
            // Without a parse task to send it later, this commit is the only moment a decided run hears of the file.
            await LateArtifactTrigger.EnqueueAsync(outbox, runId, artifact.Id, withdrawn: false, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The mapping row of a raw report: always written for the one kind that has one, because a report whose dialect
    /// cannot be resolved still leaves a report row the comparison read can show. The lookup answers the kind or the
    /// closed issue code that stood in its place, and the task carries whichever it got; the payload's names are the
    /// task's own wire shape (<c>snake_case</c>), the same text the handler binds.
    /// </summary>
    /// <param name="artifact">The row that just became <c>ready</c>; its run is the manifest read's key.</param>
    /// <param name="cancellationToken">Cancels the read and the statement.</param>
    private async Task EnqueueReportParseAsync(Artifact artifact, CancellationToken cancellationToken)
    {
        // Only raw_report reaches here, and the artifact shape CHECK gives a raw_report a run.
        var runId = artifact.RunId
            ?? throw new InvalidOperationException("a ready raw_report artifact always belongs to a run");

        var producer = await producerKinds.ReadAsync(runId, cancellationToken).ConfigureAwait(false);

        await outbox.EnqueueAsync(
            EvidenceTaskTypes.ReportParse,
            JsonSerializer.Serialize(new
            {
                run_id = runId,
                artifact_id = artifact.Id,
                producer_kind = producer.Kind,
                producer_issue = producer.Issue,
            }),
            AggregateType,
            artifact.Id,
            ParseTaskKeys.Report(artifact.Id),
            cancellationToken).ConfigureAwait(false);

        EvidgateTelemetry.RecordRawReportEnqueued(producer.Issue);
    }
}
