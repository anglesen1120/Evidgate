using System.Diagnostics;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Domain.Events;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Ingestion.Application.Commands;

/// <summary>
/// The write half of the batch ingest: the slot and job-row gates, the first-send capability seam, the case
/// attempts, the slot high-water mark, the quota, the late-reconcile trigger and the batch's own receipt.
/// </summary>
internal sealed partial class IngestEventBatchHandler
{
    /// <summary>The writes of one admitted batch, in the order their locks and invariants require.</summary>
    private async ValueTask<Result<BatchAckResult>> CommitAsync(
        PreparedBatch batch,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        var command = batch.Command;
        var gated = await BindAndGateAsync(batch, cancellationToken).ConfigureAwait(false);
        if (!gated.IsSuccess)
        {
            return Result.Failure<BatchAckResult>(gated.Error!);
        }

        var job = gated.Value;
        if (await RegisterCapabilityAsync(batch, cancellationToken).ConfigureAwait(false) is { } capabilityRefusal)
        {
            return Result.Failure<BatchAckResult>(capabilityRefusal);
        }

        var inserted = await InsertAndAckAsync(batch, job, cancellationToken).ConfigureAwait(false);
        if (!inserted.IsSuccess)
        {
            return Result.Failure<BatchAckResult>(inserted.Error!);
        }

        var written = inserted.Value;
        if (await WriteAttemptsAsync(command, written.NewlyInserted, job, cancellationToken).ConfigureAwait(false) is { } attemptRefusal)
        {
            return Result.Failure<BatchAckResult>(attemptRefusal);
        }

        // (g1) The slot high-water mark and (g2) the quota come after every step that can still refuse, so a
        // refusal rolls the slot bump and the insert back with everything else. Quota is made last: every
        // admitted transaction holds the slot row first, so no deadlock forms between the two.
        var slotMaxima = SlotMaxima(written.NewlyInserted, job);
        await UpdateSlotAsync(batch.OrgId, command.RunId, slotMaxima, cancellationToken).ConfigureAwait(false);

        if (await quota.AdmitAsync(batch.Scope.ProjectId, written.Accepted, cancellationToken).ConfigureAwait(false) is { } quotaRefusal)
        {
            return Result.Failure<BatchAckResult>(quotaRefusal);
        }

        if (batch.Late)
        {
            await EnqueueLateReconcilesAsync(command.RunId, slotMaxima, cancellationToken).ConfigureAwait(false);
        }

        var batchId = await WriteReceiptAsync(batch, written, cancellationToken).ConfigureAwait(false);

        // Counters only, never a body: the span carries the shape of the batch, the rows carry the detail.
        activity?.SetTag("ingestion.batch.accepted", written.Accepted);
        activity?.SetTag("ingestion.batch.duplicates", written.Duplicates);

        // (k) The ack exists only now, after the last row of the batch was written in this transaction.
        return Result.Success(new BatchAckResult(
            batchId,
            written.Accepted,
            written.Duplicates,
            [.. batch.Events.Select(e => new EventAck(e.Index, e.EventId, written.Acks[e.Index]))]));
    }

    /// <summary>The slot high-water mark of this batch: one statement per producer with a live newly committed event.</summary>
    private async ValueTask UpdateSlotAsync(
        Guid orgId,
        Guid runId,
        IReadOnlyList<SlotMax> slotMaxima,
        CancellationToken cancellationToken)
    {
        if (slotMaxima.Count > 0)
        {
            await db.ExecuteAsync(
                UpdateSlotSql,
                new { org_id = orgId, run_id = runId, slots = JsonSerializer.Serialize(slotMaxima) },
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The pre-insert gates that touch a row: the job row's share lock (agents), the slot bind-or-check, the
    /// planned-key gate and the job's shard gate. Answers the job as re-read under its lock.
    /// </summary>
    private async ValueTask<Result<AgentJob?>> BindAndGateAsync(PreparedBatch batch, CancellationToken cancellationToken)
    {
        var command = batch.Command;
        var job = batch.Job;

        // Lock order, which a claim, a cancel and this handler all keep: run row (the scope read before this),
        // job row (shared here), lease (re-read after the lock), producer slot (bound below). A claim takes the
        // job row exclusively before adding a lease, so the live epoch cannot be superseded until this commits.
        if (batch.Holder is { } locker && job is not null)
        {
            job = await jobs.LockAsync(locker, command.RunId, job.JobId, cancellationToken).ConfigureAwait(false);
            if (job is null)
            {
                return Result.Failure<AgentJob?>(AgentJobErrors.NotFound);
            }

            // The lease can end between the unlocked read and the lock.
            if (RefusesStale(locker, job))
            {
                return Result.Failure<AgentJob?>(AgentJobErrors.StaleLease);
            }
        }

        // The first accepted write of a slot binds it to this credential - or, for an agent, to the job, so a
        // second holder of the job can write and no holder of another job can. It runs before the planned-key
        // gate: a foreign token learns nothing about the run's planned keys.
        var bound = await producers
            .BindOrCheckAsync(
                command.RunId,
                batch.Events[0].ProducerId,
                job?.ProducerOwnerId ?? batch.Principal.CredentialId!,
                cancellationToken)
            .ConfigureAwait(false);
        if (!bound.IsSuccess)
        {
            return Result.Failure<AgentJob?>(bound.Error!);
        }

        // (d) Every execution_key must be a planned execution of the run; all failing indices are named. The
        // membership test rides the scope read's single `execution_key = ANY(@keys)` probe, so this gate costs
        // no extra statement.
        var unknown = batch.Events.Where(e => !batch.Scope.PlannedKeys.Contains(e.ExecutionKey)).ToList();
        if (unknown.Count > 0)
        {
            return Result.Failure<AgentJob?>(Error.Unprocessable(
                ApiErrorCode.UnknownExecutionKey,
                "the batch names execution keys that are not planned executions of the run",
                [.. unknown.Select(e => new ErrorDetail($"/events/{e.Index}/execution_key", "unknown_execution_key", e.Index))]));
        }

        // An agent's events must be planned in the job's own shard; a key planned in another shard refuses the
        // batch whole, after the unknown-key gate so a key planned nowhere keeps its own refusal.
        if (job is not null
            && !await jobs.AllInShardAsync(command.RunId, job.ShardId, batch.DistinctKeys, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure<AgentJob?>(Error.Unprocessable(
                ApiErrorCode.UnknownExecutionKey,
                "the batch names execution keys planned in a shard other than the job's",
                [new ErrorDetail("/events", "execution_key_other_shard")]));
        }

        return Result.Success(job);
    }

    /// <summary>The first event when it carries a sequence-1 <c>run.log</c> capability registration, else null.</summary>
    private static JsonElement? FirstSendCarrier(ParsedEvent first) =>
        first is { Type: EventBatchParser.RunLog, Sequence: 1 }
            && first.Element.ValueKind == JsonValueKind.Object
            && first.Element.TryGetProperty("ext", out var ext)
            && ext.ValueKind == JsonValueKind.Object
            && ext.TryGetProperty("capability", out _)
            ? first.Element
            : null;

    /// <summary>
    /// (e) The first-send capability seam: a sequence-1 run.log carrier registers its capability before any event
    /// row, and the audit decision is taken only once the capability step is known. An agent holds no org-level
    /// capability grant to write, so a carrier from an agent is refused before the service could register it.
    /// </summary>
    private async ValueTask<Error?> RegisterCapabilityAsync(PreparedBatch batch, CancellationToken cancellationToken)
    {
        var capabilityId = default(Guid?);
        if (FirstSendCarrier(batch.Events[0]) is { } carrier)
        {
            if (batch.Holder is not null)
            {
                return Error.Denied(
                    ApiErrorCode.PermissionDenied,
                    "an agent token cannot register a first-send capability");
            }

            var capability = await firstSend.RegisterAsync(carrier, cancellationToken).ConfigureAwait(false);
            if (!capability.IsSuccess)
            {
                return capability.Error!;
            }

            capabilityId = capability.Value.CapabilityId;

            if (capability.Value.Registered)
            {
                await ProducerCaptureControl
                    .DeclareAsync(
                        db, batch.OrgId, batch.Command.RunId, batch.Events[0].ProducerId,
                        capability.Value.CaptureControl, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        // A batch that registered an org-level adapter_capability row is audited like the registration route (the
        // row names the capability); an ordinary batch suppresses the [AuditedAction] row, because its event_batch
        // row and usage outbox row are the durable record.
        if (capabilityId is { } registeredCapability)
        {
            audit.Describe(new AuditObject("adapter_capability", registeredCapability.ToString("D")));
        }
        else
        {
            audit.Suppress();
        }

        return null;
    }

    /// <summary>The high-water mark of every producer this batch newly committed on a live lease.</summary>
    private static List<SlotMax> SlotMaxima(IReadOnlyList<ParsedEvent> newlyInserted, AgentJob? job) =>
        [.. newlyInserted
            .Where(e => !IsStaleRow(e, job))
            .GroupBy(e => e.ProducerId, StringComparer.Ordinal)
            .Select(group => new SlotMax(group.Key, group.Max(e => e.Sequence)))];

    /// <summary>
    /// (h2) Late evidence needs a reader: the run already finished as incomplete, so no finalize will close
    /// another slot and nothing else would compare these rows into a revision. One trigger per shard, through
    /// the outbox in this transaction, and only for rows that moved a slot.
    /// </summary>
    private async ValueTask EnqueueLateReconcilesAsync(
        Guid runId,
        IReadOnlyList<SlotMax> slotMaxima,
        CancellationToken cancellationToken)
    {
        foreach (var slot in slotMaxima)
        {
            await outbox.EnqueueAsync(
                RunReconcileContract.OutboxTaskType,
                RunReconcileContract.LatePayloadJson(runId, slot.producer_id),
                RunReconcileContract.AggregateType,
                runId,
                RunReconcileContract.LateIdempotencyKey(runId, slot.producer_id, slot.max_sequence),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>(i)/(j) The batch's own audit row and the once-per-accepted-batch usage outbox row.</summary>
    private async ValueTask<Guid> WriteReceiptAsync(
        PreparedBatch batch,
        InsertOutcome written,
        CancellationToken cancellationToken)
    {
        var command = batch.Command;
        var batchId = Guid.CreateVersion7();
        await db.ExecuteAsync(
            InsertBatchSql,
            new
            {
                id = batchId,
                org_id = batch.OrgId,
                run_id = command.RunId,
                producer_id = batch.Events[0].ProducerId,
                event_count = batch.Events.Count,
                bytes_in = (long)command.BytesIn,
                // The decoded size: equal to bytes_in for an identity body, the inflated size for gzip.
                bytes_expanded = (long)command.BytesExpanded,
                accepted = written.Accepted,
                duplicate = written.Duplicates,
                request_id = command.RequestId,
            },
            cancellationToken).ConfigureAwait(false);

        // Usage is metered once per accepted batch per metric, and a resend with accepted = 0 emits no row.
        if (written.Accepted > 0)
        {
            await outbox.EnqueueAsync(
                UsageTaskType,
                JsonSerializer.Serialize(new { event_batch_id = batchId, metric = UsageMetric, quantity = written.Accepted }),
                "event_batch",
                batchId,
                $"usage:batch:{batchId}:{UsageMetric}",
                cancellationToken).ConfigureAwait(false);
        }

        return batchId;
    }
}
