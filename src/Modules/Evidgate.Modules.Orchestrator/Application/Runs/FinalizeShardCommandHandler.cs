using System.Diagnostics;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Evidgate.BuildingBlocks.Canonicalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Outbox;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Orchestrator.Application.Runs;
/// <summary>
/// Handler of <see cref="FinalizeShardCommand"/> (05.3.2-T1 §5, AC1–AC3/AC6/AC7), inside the C2 pipeline's one
/// tenant transaction: nothing it writes commits unless the whole request succeeds, so a refusal leaves the slot
/// open, the run's state unchanged and no outbox row.
/// <para>
/// <b>Order of decisions.</b> The caller's credential is checked first (401, exactly like the events route), then the
/// body is validated against the contract (422 <c>request_invalid</c>, before any statement). The run is read
/// unlocked and then locked: <c>FOR NO KEY UPDATE</c> while it is <c>queued</c> or <c>running</c>, because a finalize
/// may transition such a run (see <see cref="OrchestratorSql.LockRunForFinalize"/>: the registry locks run before
/// slot), and <c>FOR SHARE</c> in every other state, which never transitions again
/// (<see cref="OrchestratorSql.ShareLockRunForFinalize"/>). Both answer existence (404), the credential's project
/// scope (403 <c>project_scope_mismatch</c>) and the project's lifecycle state (409 <c>project_deleting</c>, 403
/// <c>org_suspended</c>) — the same codes the events handler answers. The shard's identity is settled next, through
/// <see cref="IProducerRegistry.BindOrCheckAsync"/>: only the identity bound to that slot may finalize it (T9), which
/// is why a foreign caller is 403 <c>producer_slot_taken</c> and an unregistered producer 422 <c>unknown_producer</c>
/// <i>before</i> the shard number or the manifest hash is compared — a foreign caller learns nothing about either.
/// </para>
/// <para>
/// <b>Idempotency (AC6/D3).</b> <see cref="IProducerRegistry.CloseSlotAsync"/> is idempotent on
/// <c>producer_slot.closed_at</c> and answers the <b>stored</b> declaration on a repeat. A repeat writes no state,
/// enqueues no second reconcile row and applies no transition, so one finalize produces exactly one outbox row; a
/// repeat whose declared values differ from the stored pair is still <c>202</c> (the first declaration wins, the
/// stored pair stays authoritative for 05.3.2-T2 — [DECISION] Q1) and is counted and logged once.
/// </para>
/// <para>
/// The optional <c>stopped_by</c> says why the shard stopped before its tests ended: <c>shard_timeout</c> (the CLI
/// stopped it at its own time limit) or <c>setup_error</c> (its tests could not start or finish). It is stored with
/// the first close only, like the declared values, and a repeat never changes it; the reconciler then names the
/// missing code of the same name.
/// </para>
/// <para>
/// <b>Accept-and-mark (T12).</b> A finalize on a <c>collecting</c>, terminal or <c>canceled</c> run still closes its
/// slot and answers <c>202</c>; nothing here completes a run, so a canceled run's finalize marks the shard and stops.
/// A finalize that arrives before any event of a still-<c>queued</c> run steps the state
/// <c>queued → running → collecting</c> (AC7): <c>queued → collecting</c> is an undeclared forward-skip in the 00 §8.1
/// machine, and the transition command refuses forward-skips rather than widening the table ([DECISION] Q4).
/// </para>
/// <para>
/// <b>Stop.</b> While the platform has stopped hosted execution, a hosted job's finalize is 409 <c>stale_lease</c>,
/// as for a canceled job.
/// </para>
/// <para>
/// <b>Audit.</b> The applied transitions write their own canonical <c>run.state_changed</c> rows. This handler's own
/// entry (<see cref="FinalizeAuditAction"/>) is described <b>after</b> every transition returns, because the
/// transition shares the unit's single pending description slot; a duplicate finalize changes nothing, so it
/// suppresses its own entry (<see cref="IAuditTrail.Suppress"/> semantics: "an idempotent replay changed nothing").
/// </para>
/// </summary>
[AuditedAction(FinalizeShardCommandHandler.FinalizeAuditAction)]
[Permission(Permissions.Event.Write)]
internal sealed partial class FinalizeShardCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRunStateTransition runStates,
    IProducerRegistry producers,
    IAgentJobAccess jobs,
    IOutboxWriter outbox,
    IAuditTrail audit,
    ILogger<FinalizeShardCommandHandler> logger) : ICommandHandler<FinalizeShardCommand, Result>
{
    /// <summary>The <c>audit_log.action</c> of an accepted finalize (00 §7).</summary>
    internal const string FinalizeAuditAction = "run.finalize";

    /// <summary>The 00 §9.2 reason of a member the body cannot hold (the same token every Orchestrator body rule uses).</summary>
    internal const string InvalidValue = "invalid_value";

    /// <summary>The closed member set of the finalize body (00 §9.3); any other member is 422 <c>additional_properties</c>.</summary>
    private static readonly string[] Members = ["producer_id", "shard", "last_sequence", "count", "manifest_hash", "stopped_by"];

    /// <inheritdoc />
    public async ValueTask<Result> Handle(FinalizeShardCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Orchestrator, nameof(FinalizeShardCommand));

        // Fail closed: the slot's owner IS the caller's stable credential id (T9), so a principal with no credential id
        // (a member session) is nobody this route can serve. The same check and code the events route answers.
        var principal = principals.Current;
        if (principal is null || string.IsNullOrEmpty(principal.CredentialId))
        {
            return Result.Failure(UnauthenticatedProducer);
        }

        // (0) body: the member set and the five shapes. Nothing is read or written before this passes.
        var parsed = ParseBody(command.Body);
        if (!parsed.IsSuccess)
        {
            return Result.Failure(parsed.Error!);
        }

        var request = parsed.Value;
        var orgId = scopes.Require().OrgId;
        var holder = JobHolder.From(principal);

        // Read before the run lock. A stopped hosted job closes nothing, so its run cannot complete.
        if (holder?.Hosted is not null
            && !await HostedExecution.IsOpenAsync(db, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure(AgentJobErrors.StaleLease);
        }

        // An agent or hosted worker closes only a slot of a job of this run whose lease it holds or held; an unknown,
        // foreign or never-held job is the one 404 before the run is read, so the answer says nothing about the run.
        var held = await ResolveJobAsync(command.RunId, request.ProducerId, holder, cancellationToken).ConfigureAwait(false);
        if (!held.IsSuccess)
        {
            return Result.Failure(held.Error!);
        }

        // (1) The run: unlocked read, then the state-dependent lock (the events handler's pattern). An agent's
        // project scope is its job's project, never the caller's (an agent token names none).
        var locked = await LockRunAsync(orgId, command.RunId, principal, held.Value?.ProjectId, cancellationToken).ConfigureAwait(false);
        if (!locked.IsSuccess)
        {
            return Result.Failure(locked.Error!);
        }

        // A stale lease closes nothing: the job row's share lock is taken after the run row's, then its lease is
        // read again (IAgentJobAccess.LockAsync), so no claim can supersede the live epoch before this commits.
        var lease = await LockLeaseAsync(holder, command.RunId, held.Value, cancellationToken).ConfigureAwait(false);
        if (!lease.IsSuccess)
        {
            return Result.Failure(lease.Error!);
        }

        return await CloseAndAdvanceAsync(
                command, request, locked.Value, lease.Value?.ProducerOwnerId ?? principal.CredentialId, activity, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The job of the run's shard this holder holds or held, or null for a caller that leases no jobs. A holder with
    /// no such job gets the one 404; the lookup runs before any run read.
    /// </summary>
    private async ValueTask<Result<AgentJob?>> ResolveJobAsync(
        Guid runId, string producerId, JobHolder? holder, CancellationToken cancellationToken)
    {
        if (holder is null)
        {
            return Result.Success<AgentJob?>(null);
        }

        var job = await jobs.FindByShardAsync(holder, runId, producerId, cancellationToken).ConfigureAwait(false);
        return job is null
            ? Result.Failure<AgentJob?>(AgentJobErrors.NotFound)
            : Result.Success<AgentJob?>(job);
    }

    /// <summary>
    /// Reads the run unlocked, then locks it as its state allows; both reads answer the 404, the project scope and
    /// the project's lifecycle state. An agent's scope is <paramref name="jobProjectId"/>.
    /// </summary>
    private async ValueTask<Result<FinalizeRunRow>> LockRunAsync(
        Guid orgId, Guid runId, IRequestPrincipal principal, Guid? jobProjectId, CancellationToken cancellationToken)
    {
        var observed = await db.QuerySingleOrDefaultAsync<FinalizeRunRow>(
            OrchestratorSql.ReadRunForFinalize,
            new { org_id = orgId, run_id = runId },
            cancellationToken).ConfigureAwait(false);

        if (observed is null)
        {
            return Result.Failure<FinalizeRunRow>(NoSuchRun);
        }

        if (ProjectRefusal(observed, principal, jobProjectId) is { } refused)
        {
            return Result.Failure<FinalizeRunRow>(refused);
        }

        // A run that is queued or running can still transition, so it is taken FOR NO KEY UPDATE; collecting,
        // complete, incomplete and canceled never return to queued or running, so they are taken FOR SHARE, which
        // does not conflict with an event batch's FOR SHARE or with another shard's finalize.
        var run = await db.QuerySingleOrDefaultAsync<FinalizeRunRow>(
            MayTransition(observed.RunState)
                ? OrchestratorSql.LockRunForFinalize
                : OrchestratorSql.ShareLockRunForFinalize,
            new { org_id = orgId, run_id = runId },
            cancellationToken).ConfigureAwait(false);

        if (run is null)
        {
            return Result.Failure<FinalizeRunRow>(NoSuchRun);
        }

        return ProjectRefusal(run, principal, jobProjectId) is { } lockedRefusal
            ? Result.Failure<FinalizeRunRow>(lockedRefusal)
            : Result.Success(run);
    }

    /// <summary>
    /// The holder's job after its share lock (other callers pass null): the job row then its lease again, and a lease
    /// that is no longer live is the 409 that closes nothing.
    /// </summary>
    private async ValueTask<Result<AgentJob?>> LockLeaseAsync(
        JobHolder? holder, Guid runId, AgentJob? held, CancellationToken cancellationToken)
    {
        if (holder is null)
        {
            return Result.Success<AgentJob?>(null);
        }

        var job = await jobs.LockAsync(holder, runId, held!.JobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return Result.Failure<AgentJob?>(AgentJobErrors.NotFound);
        }

        return job.LiveEpoch is null
            ? Result.Failure<AgentJob?>(AgentJobErrors.StaleLease)
            : Result.Success<AgentJob?>(job);
    }

    /// <summary>
    /// Binds and closes the producer slot for <paramref name="ownerId"/> (the job for an agent, the credential
    /// otherwise), compares the declaration and then advances the run and enqueues the one reconcile row.
    /// </summary>
    private async ValueTask<Result> CloseAndAdvanceAsync(
        FinalizeShardCommand command,
        FinalizeShardRequest request,
        FinalizeRunRow run,
        string ownerId,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        // (2) the shard's identity (T9): the slot binds to this owner on a first write, and only that owner may
        // go on. A failure is the registry's own 403/422 and leaves nothing behind (the transaction rolls back).
        var bound = await producers
            .BindOrCheckAsync(command.RunId, request.ProducerId, ownerId, cancellationToken)
            .ConfigureAwait(false);

        if (!bound.IsSuccess)
        {
            return CountedFailure(bound.Error!);
        }

        // (3) the declared shard must be the slot's own 1-based manifest shard (05.3.2-T1 [DECISION] Q2).
        if (request.Shard != bound.Value.ShardIndex)
        {
            return Result.Failure(Error.Invalid(
                "shard is not the producer slot's shard index",
                [new ErrorDetail("/shard", InvalidValue)]));
        }

        // (4) the manifest hash must be the run's own (AC3). Checked after the identity, so a foreign caller never
        // learns the expected hash — and the expected value is never echoed back, only the fact that they differ.
        if (!string.Equals(request.ManifestHash, run.ManifestHash, StringComparison.Ordinal))
        {
            return Result.Failure(Error.Unprocessable(
                ApiErrorCode.ManifestInvalid,
                "manifest_hash is not the hash of the run's manifest",
                [new ErrorDetail("/manifest_hash", InvalidValue)]));
        }

        // (5) close the slot once, storing the declaration (T68). A repeat answers the STORED pair with Closed false.
        var closed = await producers
            .CloseSlotAsync(
                command.RunId,
                request.ProducerId,
                ownerId,
                request.LastSequence,
                request.Count,
                cancellationToken,
                request.StoppedBy)
            .ConfigureAwait(false);

        if (!closed.IsSuccess)
        {
            return CountedFailure(closed.Error!);
        }

        return await FinishClosureAsync(command.RunId, request, run, closed.Value, activity, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Counts a first close's shard timeout and either replays a stored close (suppressing this call's audit entry) or
    /// advances the run and enqueues the reconcile row.
    /// </summary>
    private async ValueTask<Result> FinishClosureAsync(
        Guid runId,
        FinalizeShardRequest request,
        FinalizeRunRow run,
        ProducerSlotClosure closure,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        // Counted only when this call wrote a shard_timeout close: a repeat that sends stopped_by changes nothing, so
        // it is not a second timeout, and a setup_error close is not a timeout. No labels; run and shard stay out.
        if (closure.Closed
            && string.Equals(closure.StoppedBy, ProducerSlotLimits.ShardTimeoutStopReason, StringComparison.Ordinal))
        {
            EvidgateTelemetry.RecordShardTimeout();
        }

        if (!closure.Closed)
        {
            // AC6/D3: the slot was already closed, so this request changes nothing — no transition, no outbox row, no
            // second evidence revision, and no audit entry ("an idempotent replay changed nothing").
            if (closure.DeclaredLastSequence != request.LastSequence || closure.DeclaredCount != request.Count)
            {
                EvidgateTelemetry.RecordFinalizeDeclarationMismatch();
                LogDeclarationMismatch(logger, runId, request.ProducerId, request.LastSequence, request.Count);
            }

            audit.Suppress();
            return Result.Success(StatusCodes.Status202Accepted);
        }

        return await AdvanceRunAsync(runId, run, request.ProducerId, closure, activity, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The transitions a first close causes, then the one reconcile row and this handler's audit description.
    /// </summary>
    private async ValueTask<Result> AdvanceRunAsync(
        Guid runId,
        FinalizeRunRow run,
        string producerId,
        ProducerSlotClosure closure,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        // (6a) Only the call that wrote the close moves the run: a finalize before the events of a queued run steps
        // queued -> running first (Q4), and a run that is collecting, terminal or canceled keeps its state (T12).
        if (string.Equals(run.RunState, RunStates.Queued, StringComparison.Ordinal))
        {
            var started = await runStates
                .TransitionAsync(new TransitionRunStateCommand(runId, RunStates.Running), cancellationToken)
                .ConfigureAwait(false);

            if (!started.IsSuccess)
            {
                return Result.Failure(started.Error!);
            }
        }

        if (string.Equals(run.RunState, RunStates.Queued, StringComparison.Ordinal)
            || string.Equals(run.RunState, RunStates.Running, StringComparison.Ordinal))
        {
            var collecting = await runStates
                .TransitionAsync(new TransitionRunStateCommand(runId, RunStates.Collecting), cancellationToken)
                .ConfigureAwait(false);

            if (!collecting.IsSuccess)
            {
                return Result.Failure(collecting.Error!);
            }
        }

        // (6b) One reconcile trigger per newly closed slot (Q3), in this same tenant transaction.
        await outbox.EnqueueAsync(
            RunReconcileContract.OutboxTaskType,
            RunReconcileContract.PayloadJson(
                runId, closure.ProducerId, closure.DeclaredLastSequence, closure.DeclaredCount),
            RunReconcileContract.AggregateType,
            runId,
            RunReconcileContract.IdempotencyKey(runId, closure.ProducerId),
            cancellationToken).ConfigureAwait(false);

        // (7) Our own audit description goes AFTER the transitions: they share the unit's single pending slot and
        // their Record consumes it, so a Describe made earlier would be swallowed.
        audit.Describe(new AuditObject("run", runId.ToString("D"), ProjectId: run.ProjectId));

        activity?.SetTag("evidgate.run_id", runId.ToString("D"));
        activity?.SetTag("evidgate.producer_id", producerId);

        return Result.Success(StatusCodes.Status202Accepted);
    }

    /// <summary>401: no resolved credential, so nobody can be the slot's bound identity (the events route's answer).</summary>
    private static Error UnauthenticatedProducer => new(
        ApiErrorCode.Unauthenticated,
        "no authenticated producer could be resolved",
        StatusCodes.Status401Unauthorized);

    /// <summary>404 for an unknown, another tenant's or another project's run: RLS answers all three the same way.</summary>
    private static Error NoSuchRun => Error.NotFound("no run with that id is visible to this tenant");

    /// <summary>
    /// True when the run may still transition: only <c>queued</c> and <c>running</c> can reach <c>collecting</c>, and
    /// no state returns to either of them (00 §8.1), so every other state needs no exclusive lock.
    /// </summary>
    private static bool MayTransition(string runState) =>
        string.Equals(runState, RunStates.Queued, StringComparison.Ordinal)
        || string.Equals(runState, RunStates.Running, StringComparison.Ordinal);

    /// <summary>
    /// The credential and project gates a finalize answers next: the token's project is the boundary of a
    /// <c>ci_producer</c> identity (FR-02-7, 00 §9.1), and the project's own lifecycle state mirrors the events
    /// handler's decision (suspended refuses writes, deleted is the conflict). Null when the run may go on.
    /// </summary>
    private static Error? ProjectRefusal(FinalizeRunRow run, IRequestPrincipal principal, Guid? jobProjectId)
    {
        if ((jobProjectId ?? principal.ProjectScope) is { } tokenProject && tokenProject != run.ProjectId)
        {
            return Error.Denied(
                ApiErrorCode.ProjectScopeMismatch,
                "the run belongs to a project outside the credential's scope");
        }

        if (string.Equals(run.ProjectState, "deleted", StringComparison.Ordinal))
        {
            return Error.Conflict(ApiErrorCode.ProjectDeleting, "the project is being deleted");
        }

        if (string.Equals(run.ProjectState, "suspended", StringComparison.Ordinal))
        {
            return Error.Denied(ApiErrorCode.OrgSuspended, "the project is suspended");
        }

        return null;
    }

    /// <summary>
    /// The registry's failure, counted when it is the T9 abuse signal (a slot bound to another identity) and returned
    /// unchanged otherwise. The close repeats the same identity check, so both calls feed the one counter.
    /// </summary>
    private static Result CountedFailure(Error error)
    {
        if (string.Equals(error.Code, ApiErrorCode.ProducerSlotTaken, StringComparison.Ordinal))
        {
            EvidgateTelemetry.RecordFinalizeProducerSlotTaken();
        }

        return Result.Failure(error);
    }


    /// <summary>An event line of the report: the run, the shard and the two numbers this caller sent. Never a token or a CI reference.</summary>
    [LoggerMessage(
        EventId = 2420,
        Level = LogLevel.Warning,
        Message = "a repeat finalize declared last_sequence {LastSequence} and count {Count} for run {RunId}, producer {ProducerId}; the stored declaration stays authoritative")]
    private static partial void LogDeclarationMismatch(
        ILogger logger,
        Guid runId,
        string producerId,
        long lastSequence,
        int count);

    /// <summary>
    /// The run row <see cref="OrchestratorSql.ReadRunForFinalize"/> and its two lock variants return (Dapper maps the
    /// snake_case columns).
    /// </summary>
    private sealed class FinalizeRunRow
    {
        public Guid ProjectId { get; set; }

        public string ProjectState { get; set; } = string.Empty;

        public string RunState { get; set; } = string.Empty;

        public string ManifestHash { get; set; } = string.Empty;
    }
}
