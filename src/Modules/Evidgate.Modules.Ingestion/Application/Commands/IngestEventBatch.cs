using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Serialization;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Observability.Correlation;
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
using Evidgate.Modules.Ingestion.Domain;
using Evidgate.Modules.Ingestion.Domain.Events;
using Evidgate.Modules.Orchestrator.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Ingestion.Application.Commands;

/// <summary>
/// The 04.1.1-T1 hot path: one atomic event batch (<c>POST /v1/runs/{r}/events</c>, 00 §9.3/§9.4).
/// The command carries the route's run id, the raw body bytes and the request id; the handler owns
/// the whole decision list of the task file §5 (edge validation → scope → producer binding →
/// planned-key gate → first-send capability → one insert → case attempts → slot/ledger rows) inside the
/// C2 pipeline's tenant transaction, so a refusal leaves no row behind.
/// <para>
/// Not an <c>IIdempotentCommand</c> (D2): the route is exempt from <c>Idempotency-Key</c>
/// (contracts/README.md), the batch carries its own per-event <c>event_id</c> dedupe, and a resend
/// must be answered with the per-event <c>duplicate</c> acks rather than a cached response.
/// </para>
/// </summary>
/// <param name="RunId">The run of the route's <c>{r}</c> segment.</param>
/// <param name="Body">The raw UTF-8 request body: the bytes as sent when identity, the decoded bytes when <c>Content-Encoding: gzip</c> (04.1.1-T3).</param>
/// <param name="RequestId">The <c>X-Request-Id</c> the host echoed; the batch's audit row carries it.</param>
/// <param name="BytesIn">The as-sent (compressed, for gzip) body size, already capped at 1 MiB by the endpoint; the handler's transport cap compares against this, never the decoded size.</param>
/// <param name="BytesExpanded">The decoded body size: equal to <paramref name="BytesIn"/> for identity, the inflated size for gzip.</param>
internal sealed record IngestEventBatch(
    Guid RunId,
    [property: JsonIgnore] ReadOnlyMemory<byte> Body,
    string RequestId,
    int BytesIn,
    int BytesExpanded) : ICommand<Result<BatchAckResult>>;

/// <summary>The 200 body of <c>POST /v1/runs/{r}/events</c> (00 §9.4, D3): the batch row, its counts and one ack per event in request order.</summary>
/// <param name="BatchId">The <c>event_batch</c> row written by this accepted batch.</param>
/// <param name="Accepted">How many events were newly committed.</param>
/// <param name="Duplicates">How many events were already on file with the identical canonical payload.</param>
/// <param name="Acks">One ack per event of the request, in request order.</param>
internal sealed record BatchAckResult(
    Guid BatchId,
    int Accepted,
    int Duplicates,
    IReadOnlyList<EventAck> Acks);

/// <summary>One event's per-event ack (00 §9.4): <c>accepted</c> when the row was committed by this batch, <c>duplicate</c> when it was already on file.</summary>
/// <param name="Index">The 0-based position of the event in the request (00 §9.2 detail index).</param>
/// <param name="EventId">The event's client-assigned id.</param>
/// <param name="Ack"><c>accepted</c> or <c>duplicate</c>.</param>
internal sealed record EventAck(int Index, Guid EventId, string Ack);

/// <summary>
/// Handler of <see cref="IngestEventBatch"/> (04.1.1-T1, task file §5/§8): the whole batch is validated,
/// canonicalised and committed atomically, and the ack of an event exists only after the commit.
/// <para>
/// Audit: an ordinary batch declares the rule's <c>[AuditedAction]</c> and then suppresses the row itself.
/// The ingest route is the highest-frequency mutation in the system (500 events per call) and carries no
/// security decision of its own, so the durable record of the batch is its <c>event_batch</c> row
/// (actor-visible counts, bytes, request id) plus the <c>usage.batch_accepted</c> outbox row — one audit
/// row per accepted batch would flood the trail for no reviewer value (00 §5.7 P5). The one exception is
/// the org-level <c>adapter_capability</c> write of a first-send batch: it is audited exactly like the
/// 04.7.1-T2.3 route's own registration, so the suppression decision is taken only after the capability
/// step (S-1). The transition's own <c>run.state_changed</c> audit row is written by 05's
/// <c>IRunStateTransition</c> before that decision and is never suppressed by it.
/// </para>
/// <para>
/// <b>Lock order</b> (04.1.1-T4, ruling T13 + the 05.3.1 lock-order rule): the first accepted batch of a
/// <c>queued</c> run drives <c>queued → running</c> through 05's <c>IRunStateTransition</c>, which loads
/// the run row <c>FOR NO KEY UPDATE</c>; the scope read below loads the same row <c>FOR SHARE</c>. Because
/// two callers that share-lock a row and then upgrade to <c>NO KEY UPDATE</c> deadlock (40P01), this
/// handler takes the stronger lock <b>first</b>: one unlocked, RLS-scoped read of <c>run.state</c> decides
/// whether the run is <c>queued</c>, and only then is the transition called — before any shared read. A
/// batch on a <c>running</c>/<c>collecting</c>/terminal run skips the transition entirely, so the ingest
/// hot path keeps its single <c>FOR SHARE</c> read (T101) and a run is never re-transitioned. A batch this
/// handler refuses after the transition rolls it back with everything else, so the run is <c>queued</c>
/// again; the only residual cost of that path is that the abandoned transaction keeps the run's
/// <c>FOR NO KEY UPDATE</c> lock for the rest of its statements (QA finding O1, S43).
/// </para>
/// <para>
/// An agent token names no project: its job supplies the project, the shard (= producer id) and the lease
/// epochs, and it writes only through a job of the run whose lease its identity holds or held. After the run
/// row's <c>FOR SHARE</c> the job row is shared (<c>IAgentJobAccess.LockAsync</c>), so no claim can
/// supersede the live epoch until this batch commits; an event whose epoch is not live is stored
/// <c>stale = true</c>, evidence only, and writes no attempt, no slot high-water mark and no late trigger.
/// </para>
/// </summary>
[AuditedAction("event.batch.ingest")]
[Permission(Permissions.Event.Write)]
internal sealed partial class IngestEventBatchHandler(
    Lazy<ContractSchemaSet> schemas,
    FirstSendCapabilityService firstSend,
    IRunEventScope runScopes,
    IRunStateTransition runStates,
    IngestQuotaAdmission quota,
    IProducerRegistry producers,
    ICaseAttemptWriter attempts,
    IOutboxWriter outbox,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IAgentJobAccess jobs,
    IAuditTrail audit,
    ILogger<IngestEventBatchHandler> logger) : ICommandHandler<IngestEventBatch, Result<BatchAckResult>>
{
    /// <summary>The per-event ack of a row this batch committed (00 §9.4).</summary>
    internal const string AcceptedAck = "accepted";

    /// <summary>The per-event ack of a row already on file with the identical canonical payload (00 §9.4).</summary>
    internal const string DuplicateAck = "duplicate";

    /// <summary>The reason the parser reports for a body over the route's transport cap (04.1.1-T1.2).</summary>
    internal const string TooLargeReason = "too_large";

    /// <summary>The V1 usage metric name (04.8.1 §4: one metric, <c>event</c>).</summary>
    internal const string UsageMetric = "event";

    /// <summary>The outbox task type of the usage row (04.8.1 §4, 04.1.1 §7).</summary>
    internal const string UsageTaskType = "usage.batch_accepted";

    /// <summary>The 00 §8.1 state whose first accepted event drives the transition to <see cref="RunningState"/> (T13).</summary>
    internal const string QueuedState = "queued";

    /// <summary>The 00 §8.1 state the first accepted event moves a queued run to (T13).</summary>
    internal const string RunningState = "running";

    /// <summary>One event's row of the <c>jsonb_to_recordset</c> insert; property names are the column names.</summary>
    private sealed record EventRow(
        Guid id,
        Guid event_id,
        string producer_id,
        long sequence,
        Guid? job_id,
        long? epoch,
        string execution_key,
        int attempt_no,
        string type,
        string? raw_status,
        string? normalized_status,
        long? duration_ms,
        DateTimeOffset occurred_at,
        string payload_hash,
        string payload,
        IReadOnlyList<Guid> artifact_ids,
        bool? stale);

    /// <summary>One producer slot's high-water mark of this batch.</summary>
    private sealed record SlotMax(string producer_id, long max_sequence);

    /// <summary>One event's attempt slot, index-aligned with <see cref="CaseAttemptInput"/>.</summary>
    private sealed record AttemptSlot(int EventIndex, CaseAttemptInput Input);

    /// <summary>What one batch carries past its read-only gates: the caller, the job it writes through and the run's admission.</summary>
    private sealed record PreparedBatch(
        IngestEventBatch Command,
        IRequestPrincipal Principal,
        IReadOnlyList<ParsedEvent> Events,
        Guid OrgId,
        IReadOnlySet<string> DistinctKeys,
        Guid? IdentityId,
        AgentJob? Job,
        RunEventScope Scope,
        bool AfterCancel,
        bool Late);

    /// <summary>The run scope and the two evidence markers the admission decision added.</summary>
    private sealed record BatchAdmission(RunEventScope Scope, bool AfterCancel, bool Late);

    /// <summary>The batch's first occurrence of each event_id and the in-batch duplicates it excludes.</summary>
    private sealed record BatchDedupe(List<ParsedEvent> ToInsert, bool[] InBatchDuplicate);

    /// <summary>The acks and counts of one insert, plus the events this batch actually committed.</summary>
    private sealed record InsertOutcome(
        string[] Acks,
        int Accepted,
        int Duplicates,
        IReadOnlyList<ParsedEvent> NewlyInserted);

    /// <inheritdoc />
    public async ValueTask<Result<BatchAckResult>> Handle(
        IngestEventBatch command,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Ingestion, nameof(IngestEventBatch));

        // The ids a trace needs exist before parsing, so a refused batch is still attributable
        // without carrying any body value; producer and event count follow the parse. The run id is
        // tagged in the canonical D form, the same text the edge and the task carrier write.
        activity?.SetTag(CorrelationNames.RunId, command.RunId.ToString("D", CultureInfo.InvariantCulture));
        activity?.SetTag(CorrelationNames.RequestId, command.RequestId);

        // The caller's identity is settled before the body is looked at: neither guard depends on it.
        if (principals.Current is not { } principal)
        {
            return Result.Failure<BatchAckResult>(Unauthenticated());
        }

        if (CallerRefusal(principal) is { } refused)
        {
            return Result.Failure<BatchAckResult>(refused);
        }

        var parsed = ParseBatch(command);
        if (!parsed.IsSuccess)
        {
            return Result.Failure<BatchAckResult>(parsed.Error!);
        }

        var events = parsed.Value;
        var producerId = events[0].ProducerId;
        activity?.SetTag(EvidgateTelemetry.ProducerIdTag, producerId);
        activity?.SetTag(EvidgateTelemetry.EventCountTag, events.Count);
        var orgId = scopes.Require().OrgId;

        var prepared = await PrepareAsync(command, principal, events, orgId, cancellationToken).ConfigureAwait(false);
        return prepared.IsSuccess
            ? await CommitAsync(prepared.Value, activity, cancellationToken).ConfigureAwait(false)
            : Result.Failure<BatchAckResult>(prepared.Error!);
    }

    /// <summary>401 when no producer credential could be resolved.</summary>
    private static Error Unauthenticated() => new(
        ApiErrorCode.Unauthenticated,
        "no authenticated producer could be resolved",
        StatusCodes.Status401Unauthorized);

    /// <summary>
    /// The credential guards that precede the body: a caller with no stable credential id is 401; a non-agent
    /// producer credential must name the one project it writes for, while an agent names none because its
    /// project always comes from the job it leases.
    /// </summary>
    private static Error? CallerRefusal(IRequestPrincipal principal)
    {
        if (string.IsNullOrEmpty(principal.CredentialId))
        {
            // Fail closed: the slot owner is the caller's stable credential id (T9).
            return Unauthenticated();
        }

        return principal.Kind is PrincipalKind.ServicePrincipal or PrincipalKind.ApiToken && principal.ProjectScope is null
            ? Error.Forbidden("the events route requires a project-scoped producer token")
            : null;
    }

    /// <summary>The edge cap and the one parse of the body, after the size limit that bounds them.</summary>
    private Result<IReadOnlyList<ParsedEvent>> ParseBatch(IngestEventBatch command)
    {
        // (a) The edge cap comes from the schema itself (event-envelope.v1's x-max-bytes), so the limit has
        // one home. It bounds the body as sent, not the decoded size: a gzip body may legitimately inflate
        // past 1 MiB up to the expanded-body cap, so the comparison uses BytesIn.
        if (schemas.Value.MaxBytes(ContractSchemaKeys.EventEnvelope) is { } maxBytes
            && command.BytesIn > maxBytes)
        {
            IngestBatchRejection.Record(
                logger, IngestBatchRejection.BodyTooLarge, command.RequestId, command.RunId, command.BytesIn, command.BytesExpanded);

            return Result.Failure<IReadOnlyList<ParsedEvent>>(TooLarge());
        }

        // (b) One parse of the body: EventBatchParser is the hand-written edge validator of this route and
        // already reports the closed type set, the member shapes and the per-event details with their index.
        var parsed = EventBatchParser.Parse(command.Body);
        if (parsed.IsAccepted)
        {
            return Result.Success(parsed.Events);
        }

        if (parsed.Errors.Any(error => error.Reason == TooLargeReason))
        {
            // The bytes cap of (a) already passed, so the only too_large the parser can report is the
            // 500-event cap: one refusal, one counter bump and one log line.
            IngestBatchRejection.Record(
                logger, IngestBatchRejection.EventCount, command.RequestId, command.RunId, command.BytesIn, command.BytesExpanded);

            return Result.Failure<IReadOnlyList<ParsedEvent>>(TooLarge());
        }

        return Result.Failure<IReadOnlyList<ParsedEvent>>(Error.Unprocessable(
            ApiErrorCode.EventInvalid,
            "the event batch was rejected",
            parsed.Errors));
    }

    /// <summary>
    /// The read-only gates: the job a lease holder writes through, the queued run's transition, and the run's
    /// scope with the admission decision. Every refusal here commits nothing.
    /// </summary>
    private async ValueTask<Result<PreparedBatch>> PrepareAsync(
        IngestEventBatch command,
        IRequestPrincipal principal,
        IReadOnlyList<ParsedEvent> events,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        var identityId = AgentCaller.IdentityId(principal);
        var job = await ResolveJobAsync(command, identityId, events, cancellationToken).ConfigureAwait(false);
        if (!job.IsSuccess)
        {
            return Result.Failure<PreparedBatch>(job.Error!);
        }

        if (await AdvanceQueuedAsync(command, orgId, events, job.Value, cancellationToken).ConfigureAwait(false) is { } advance)
        {
            return Result.Failure<PreparedBatch>(advance);
        }

        // (c) Scope: one read answers the run's existence, its state and the planned execution keys (T90).
        var distinctKeys = events.Select(e => e.ExecutionKey).ToHashSet(StringComparer.Ordinal);
        var admitted = await ReadScopeAsync(command.RunId, principal, distinctKeys, cancellationToken).ConfigureAwait(false);
        if (!admitted.IsSuccess)
        {
            return Result.Failure<PreparedBatch>(admitted.Error!);
        }

        return Result.Success(new PreparedBatch(
            command, principal, events, orgId, distinctKeys, identityId, job.Value,
            admitted.Value.Scope, admitted.Value.AfterCancel, admitted.Value.Late));
    }

    /// <summary>
    /// The queued run's <c>queued → running</c> transition before any shared read. An agent batch moves a queued
    /// run only when it carries the epoch that was live when it arrived: stale evidence alone moves nothing.
    /// </summary>
    private async ValueTask<Error?> AdvanceQueuedAsync(
        IngestEventBatch command,
        Guid orgId,
        IReadOnlyList<ParsedEvent> events,
        AgentJob? job,
        CancellationToken cancellationToken)
    {
        var runState = await db
            .ScalarAsync<string>(ReadRunStateSql, new { org_id = orgId, run_id = command.RunId }, cancellationToken)
            .ConfigureAwait(false);

        var firstAccepted = job is null
            || (job.LiveEpoch is { } live && events.Any(e => e.Epoch == live));
        if (!string.Equals(runState, QueuedState, StringComparison.Ordinal) || !firstAccepted)
        {
            return null;
        }

        var transition = await runStates
            .TransitionAsync(new TransitionRunStateCommand(command.RunId, RunningState), cancellationToken)
            .ConfigureAwait(false);

        // The only reachable failure of this edge is 404 (the run is not visible to this tenant, which
        // the scope read would answer the same way): a queued source cannot produce a forward-skip, and
        // no ExpectedVersion is passed, so no 409/412 is reachable. A no-op outcome is a success.
        return transition.IsSuccess ? null : transition.Error!;
    }

    /// <summary>
    /// The scope read (<c>FOR SHARE</c> on the run row) and the admission decision it feeds: the token project's
    /// boundary, a deleting or suspended project, and a run closed outside its late window.
    /// </summary>
    private async ValueTask<Result<BatchAdmission>> ReadScopeAsync(
        Guid runId,
        IRequestPrincipal principal,
        IReadOnlySet<string> distinctKeys,
        CancellationToken cancellationToken)
    {
        var scope = await runScopes.ReadAsync(runId, distinctKeys, cancellationToken).ConfigureAwait(false);
        if (scope is null)
        {
            return Result.Failure<BatchAdmission>(Error.NotFound("no such run"));
        }

        // The token's project scope is the boundary of a ci_producer credential (FR-02-7, 00 §9.1).
        if (principal.ProjectScope is { } tokenProject && tokenProject != scope.ProjectId)
        {
            return Result.Failure<BatchAdmission>(Error.Denied(
                ApiErrorCode.ProjectScopeMismatch,
                "the run belongs to a project outside the credential's scope"));
        }

        // A canceled run still accepts events and marks them after_cancel; an incomplete run still accepts late
        // evidence inside its late window, and a complete run inside the window that starts at its own
        // completion instant, each marked late = true - after the window either answers 409 run_closed.
        var admission = RunAdmissionPolicy.Decide(scope.ProjectState, scope.RunState, scope.LateWindowOpen);
        var refusal = admission.Refusal;
        if (string.Equals(refusal, RunAdmissionPolicy.ProjectDeleted, StringComparison.Ordinal))
        {
            return Result.Failure<BatchAdmission>(Error.Conflict(
                ApiErrorCode.ProjectDeleting,
                "the project is being deleted"));
        }

        if (string.Equals(refusal, RunAdmissionPolicy.ProjectSuspended, StringComparison.Ordinal))
        {
            return Result.Failure<BatchAdmission>(Error.Denied(
                ApiErrorCode.OrgSuspended,
                "the project is suspended"));
        }

        if (string.Equals(refusal, RunAdmissionPolicy.RunClosed, StringComparison.Ordinal))
        {
            return Result.Failure<BatchAdmission>(Error.Conflict(
                ApiErrorCode.RunClosed,
                "the run no longer accepts events"));
        }

        return Result.Success(new BatchAdmission(scope, admission.AfterCancel, admission.Late));
    }

    private static Error TooLarge() => new(
        ApiErrorCode.BatchTooLarge,
        "the event batch exceeds the route's transport cap",
        StatusCodes.Status413PayloadTooLarge);

    /// <summary>
    /// The server-side status normalisation of 05.3.3 (<c>CaseAttemptStatus.Normalize</c>) mirrored for the
    /// one reader that lives in this module: the <c>event.normalized_status</c> column of a <c>test.finished</c>
    /// event (00 §8.3). The rule lives in the Orchestrator module's domain and is not reachable across the
    /// module edge at runtime, so the table is repeated here; it is the closed vocabulary of
    /// <c>contracts/adapter/playwright-mapping.md</c> §status. It is an exact mirror — including
    /// null/empty/unknown mapping to <c>error</c> — and a parity unit test pins it to
    /// <c>CaseAttemptStatus.Normalize</c> over the whole vocabulary.
    /// </summary>
    internal static string Normalize(string? raw, bool xfail) => raw switch
    {
        "passed" => xfail ? "failed" : "passed",
        "failed" => xfail ? "passed" : "failed",
        "timedOut" or "timed_out" => "timed_out",
        "skipped" => "skipped",
        "interrupted" or "error" => "error",
        // Anything else normalises to error: an unknown producer value is a failure, never a pass.
        _ => "error",
    };
}
