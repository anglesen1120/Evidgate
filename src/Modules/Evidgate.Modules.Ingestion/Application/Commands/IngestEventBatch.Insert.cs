using System.Text.Json;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Domain.Events;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Ingestion.Application.Commands;

/// <summary>
/// The one-statement event insert and its read-back: the in-batch event_id dedupe, the <c>on conflict do
/// nothing</c> round trip, the acks and counts, and the case attempts of the events this batch committed.
/// </summary>
internal sealed partial class IngestEventBatchHandler
{
    /// <summary>The batch's own event_id dedupe: one first occurrence per id, an in-batch duplicate excluded from the write.</summary>
    private static Result<BatchDedupe> DedupeInBatch(IReadOnlyList<ParsedEvent> events)
    {
        var firstByEventId = new Dictionary<Guid, ParsedEvent>(events.Count);
        var inBatchDuplicate = new bool[events.Count];
        var toInsert = new List<ParsedEvent>(events.Count);
        for (var i = 0; i < events.Count; i++)
        {
            var candidate = events[i];
            if (firstByEventId.TryGetValue(candidate.EventId, out var first))
            {
                if (!string.Equals(first.PayloadHash, candidate.PayloadHash, StringComparison.Ordinal))
                {
                    // One event_id, two canonical payloads inside one batch — the whole batch is refused.
                    return Result.Failure<BatchDedupe>(Error.Conflict(
                        ApiErrorCode.DuplicateDifferentPayload,
                        "an event_id of this batch is repeated with a different payload",
                        [new ErrorDetail($"/events/{candidate.Index}/event_id", ApiErrorCode.DuplicateDifferentPayload, candidate.Index)]));
                }

                inBatchDuplicate[i] = true;
                continue;
            }

            firstByEventId.Add(candidate.EventId, candidate);
            toInsert.Add(candidate);
        }

        return Result.Success(new BatchDedupe(toInsert, inBatchDuplicate));
    }

    /// <summary>One event's insert row: the status is normalised only for a finished test, and the stale flag is the agent's own.</summary>
    private static EventRow ToEventRow(ParsedEvent e, AgentJob? job) => new(
        Guid.CreateVersion7(),
        e.EventId,
        e.ProducerId,
        e.Sequence,
        e.JobId,
        e.Epoch,
        e.ExecutionKey,
        e.AttemptNo,
        e.Type,
        e.RawStatus,
        // 00 §8.3 defines a normalised status only for a finished attempt's outcome; the other types
        // (test.started/test.step/run.log/…) carry no verdict, so the column stays NULL for them.
        string.Equals(e.Type, EventBatchParser.TestFinished, StringComparison.Ordinal)
            ? Normalize(e.RawStatus, e.Xfail)
            : null,
        e.DurationMs,
        e.OccurredAt,
        e.PayloadHash,
        e.PayloadJson,
        e.ArtifactIds,
        job is null ? null : IsStaleRow(e, job));

    /// <summary>
    /// (f) One round trip inserts the whole batch. <c>on conflict do nothing</c> covers both unique keys of
    /// <c>event</c>, so a duplicate and a reused sequence never raise: a caught 23505 would abort the transaction
    /// and could not be probed from inside it. The read-back tells the three cases apart.
    /// </summary>
    private async ValueTask<Result<InsertOutcome>> InsertAndAckAsync(
        PreparedBatch batch,
        AgentJob? job,
        CancellationToken cancellationToken)
    {
        var dedupe = DedupeInBatch(batch.Events);
        if (!dedupe.IsSuccess)
        {
            return Result.Failure<InsertOutcome>(dedupe.Error!);
        }

        var toInsert = dedupe.Value.ToInsert;
        var rows = toInsert.Select(e => ToEventRow(e, job)).ToList();
        var insertedIds = (await db.QueryAsync<Guid>(
            InsertEventsSql,
            new
            {
                org_id = batch.OrgId,
                run_id = batch.Command.RunId,
                after_cancel = batch.AfterCancel,
                late = batch.Late,
                events = JsonSerializer.Serialize(rows),
            },
            cancellationToken).ConfigureAwait(false)).ToHashSet();

        // An in-batch duplicate is acked without a row of its own: its event_id is on file exactly once.
        var acks = new string[batch.Events.Count];
        var duplicates = 0;
        for (var i = 0; i < batch.Events.Count; i++)
        {
            if (dedupe.Value.InBatchDuplicate[i])
            {
                acks[batch.Events[i].Index] = DuplicateAck;
                duplicates++;
            }
        }

        var accepted = 0;
        if (insertedIds.Count == toInsert.Count)
        {
            foreach (var e in toInsert)
            {
                acks[e.Index] = AcceptedAck;
                accepted++;
            }
        }
        else
        {
            var skipped = await AckSkippedAsync(batch, toInsert, insertedIds, acks, cancellationToken).ConfigureAwait(false);
            if (!skipped.IsSuccess)
            {
                return Result.Failure<InsertOutcome>(skipped.Error!);
            }

            (accepted, duplicates) = (skipped.Value.Accepted, duplicates + skipped.Value.Duplicates);
        }

        return Result.Success(new InsertOutcome(
            acks, accepted, duplicates, [.. toInsert.Where(e => insertedIds.Contains(e.EventId))]));
    }

    /// <summary>
    /// The read-back of rows the insert skipped: a stored event_id with the same payload is a duplicate, with a
    /// different payload a conflict, and an absent event_id means the sequence key of another event holds it.
    /// </summary>
    private async ValueTask<Result<(int Accepted, int Duplicates)>> AckSkippedAsync(
        PreparedBatch batch,
        IReadOnlyList<ParsedEvent> toInsert,
        HashSet<Guid> insertedIds,
        string[] acks,
        CancellationToken cancellationToken)
    {
        var stored = await IngestEventReads
            .ReadStoredAsync(
                db,
                batch.OrgId,
                batch.Command.RunId,
                toInsert.Where(e => !insertedIds.Contains(e.EventId)).Select(e => e.EventId),
                cancellationToken)
            .ConfigureAwait(false);

        var accepted = 0;
        var duplicates = 0;
        foreach (var e in toInsert)
        {
            if (insertedIds.Contains(e.EventId))
            {
                acks[e.Index] = AcceptedAck;
                accepted++;
                continue;
            }

            if (stored.TryGetValue(e.EventId, out var hash))
            {
                if (!string.Equals(hash, e.PayloadHash, StringComparison.Ordinal))
                {
                    return Result.Failure<(int Accepted, int Duplicates)>(Error.Conflict(
                        ApiErrorCode.DuplicateDifferentPayload,
                        "an event_id of this batch is already stored with a different payload",
                        [new ErrorDetail($"/events/{e.Index}/event_id", ApiErrorCode.DuplicateDifferentPayload, e.Index)]));
                }

                acks[e.Index] = DuplicateAck;
                duplicates++;
                continue;
            }

            // Not inserted and no row with this event_id exists, so the sequence key of another event holds
            // this sequence — a reused sequence is refused, never a 500.
            return Result.Failure<(int Accepted, int Duplicates)>(Error.Unprocessable(
                ApiErrorCode.SequenceReused,
                "a sequence of this batch is already stored for the producer",
                [new ErrorDetail($"/events/{e.Index}/sequence", ApiErrorCode.SequenceReused, e.Index)]));
        }

        return Result.Success((accepted, duplicates));
    }

    /// <summary>
    /// (g) Case attempts: the newly committed finished events of a live lease reach the writer, which dedupes
    /// itself and rolls the whole batch back on any refusal. A stale agent event is evidence only and writes none.
    /// </summary>
    private async ValueTask<Error?> WriteAttemptsAsync(
        IngestEventBatch command,
        IReadOnlyList<ParsedEvent> newlyInserted,
        AgentJob? job,
        CancellationToken cancellationToken)
    {
        var attemptSlots = newlyInserted
            .Where(e => !IsStaleRow(e, job)
                && string.Equals(e.Type, EventBatchParser.TestFinished, StringComparison.Ordinal)
                && e.RawStatus is not null)
            .Select(e => new AttemptSlot(e.Index, new CaseAttemptInput(
                e.ExecutionKey,
                e.AttemptNo,
                e.RawStatus!,
                StartedAt: null,
                FinishedAt: e.OccurredAt,
                // The attempt column is int while the envelope's duration is a JSON number; a value past
                // int.MaxValue is dropped rather than truncated (the event row keeps the exact value).
                DurationMs: e.DurationMs is { } ms and <= int.MaxValue ? (int)ms : null,
                Xfail: e.Xfail,
                JobId: e.JobId)))
            .ToList();

        if (attemptSlots.Count == 0)
        {
            return null;
        }

        var outcomes = await attempts
            .WriteAttemptsAsync(command.RunId, [.. attemptSlots.Select(slot => slot.Input)], cancellationToken)
            .ConfigureAwait(false);

        for (var i = 0; i < outcomes.Count; i++)
        {
            var outcome = outcomes[i];
            if (!outcome.IsRefusal)
            {
                continue;
            }

            var index = attemptSlots[i].EventIndex;
            return outcome.Status switch
            {
                CaseAttemptWriteStatus.UnknownExecution => Error.Unprocessable(
                    ApiErrorCode.UnknownExecutionKey,
                    "an execution key of this batch is not a planned execution of the run",
                    [new ErrorDetail($"/events/{index}/execution_key", "unknown_execution_key", index)]),
                CaseAttemptWriteStatus.DuplicateDifferentPayload => Error.Conflict(
                    ApiErrorCode.DuplicateDifferentPayload,
                    "the case attempt slot already holds a different payload",
                    [new ErrorDetail($"/events/{index}/status", "duplicate_different_payload", index)]),
                _ => Error.Unprocessable(
                    ApiErrorCode.EventInvalid,
                    "the case attempt of this event was rejected",
                    [new ErrorDetail($"/events/{index}/status", outcome.Reason ?? "invalid", index)]),
            };
        }

        return null;
    }
}
