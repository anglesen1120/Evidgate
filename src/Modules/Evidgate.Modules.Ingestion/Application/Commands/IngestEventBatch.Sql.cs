namespace Evidgate.Modules.Ingestion.Application.Commands;

internal sealed partial class IngestEventBatchHandler
{
    /// <summary>
    /// The unlocked, RLS-scoped read of the run's state: it decides whether the first accepted batch must take
    /// the run row <c>FOR NO KEY UPDATE</c> up front (the <c>queued → running</c> transition) or can keep the
    /// plain <c>FOR SHARE</c> scope read. The transition re-checks the state under its own lock.
    /// </summary>
    private const string ReadRunStateSql = """
        select state from public.run where org_id = @org_id and id = @run_id
        """;

    /// <summary>
    /// One statement for the whole batch; the parameter is the batch as a JSON array. An agent row carries its
    /// own <c>stale</c> flag (true when its epoch is not the job's live epoch); a CI row leaves it null and the
    /// run's CI attempt is the current epoch, so a declared epoch that differs marks the row stale.
    /// </summary>
    private const string InsertEventsSql = """
        insert into public.event (
            id, org_id, run_id, event_id, producer_id, sequence, job_id, epoch, execution_key,
            attempt_no, type, raw_status, normalized_status, duration_ms, occurred_at, payload_hash,
            payload, artifact_ids, after_cancel, late, stale)
        select
            x.id, @org_id, @run_id, x.event_id, x.producer_id, x.sequence, x.job_id, x.epoch,
            x.execution_key, x.attempt_no, x.type, x.raw_status, x.normalized_status, x.duration_ms,
            x.occurred_at, x.payload_hash, x.payload::jsonb, x.artifact_ids, @after_cancel, @late,
            coalesce(x.stale, (x.epoch is not null
             and coalesce(pg_input_is_valid(r.ci_run_ref->>'run_attempt', 'bigint'), false)
             and x.epoch <> (r.ci_run_ref->>'run_attempt')::bigint))
        from jsonb_to_recordset(@events::jsonb) as x (
            id uuid, event_id uuid, producer_id text, sequence bigint, job_id uuid, epoch bigint,
            execution_key text, attempt_no integer, type text, raw_status text, normalized_status text,
            duration_ms bigint, occurred_at timestamptz, payload_hash text, payload text, artifact_ids uuid[],
            stale boolean)
        join public.run r on r.org_id = @org_id and r.id = @run_id
        on conflict do nothing
        returning event_id
        """;

    /// <summary>The high-water mark of every producer of the batch (the <c>last_sequence</c> column grant).</summary>
    private const string UpdateSlotSql = """
        update public.producer_slot s
        set last_sequence = greatest(s.last_sequence, m.max_sequence)
        from jsonb_to_recordset(@slots::jsonb) as m (producer_id text, max_sequence bigint)
        where s.org_id = @org_id and s.run_id = @run_id and s.producer_id = m.producer_id
        """;

    /// <summary>The batch's own audit row (its durable receipt: counts, bytes, request id).</summary>
    private const string InsertBatchSql = """
        insert into public.event_batch (
            id, org_id, run_id, producer_id, event_count, bytes_in, bytes_expanded, accepted,
            duplicate, request_id)
        values (
            @id, @org_id, @run_id, @producer_id, @event_count, @bytes_in, @bytes_expanded, @accepted,
            @duplicate, @request_id)
        """;
}
