namespace Evidgate.Modules.Ingestion.Contracts;

/// <summary>
/// The current tenant's accepted event batches, and the one way to meter one of them. It is what the metering task
/// runs, so a second caller writes the very same ledger entry: a task delivered late after it is a duplicate, never a
/// conflict. Every call runs inside the caller's ambient tenant transaction and commits nothing.
/// </summary>
public interface IAcceptedBatchMetering
{
    /// <summary>
    /// The batches that accepted at least one event, after <paramref name="after"/> and received before
    /// <paramref name="createdBefore"/>, oldest first by receipt time and then id.
    /// </summary>
    /// <param name="after">The keyset position to read past.</param>
    /// <param name="createdBefore">The exclusive upper bound on the receipt time.</param>
    /// <param name="limit">The most batches to return.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<IReadOnlyList<AcceptedBatch>> ListAsync(
        AcceptedBatchCursor after,
        DateTimeOffset createdBefore,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Records the ledger entry of one accepted batch of the current tenant.</summary>
    /// <param name="batchId">The accepted batch receipt.</param>
    /// <param name="cancellationToken">Cancels the reads and the write.</param>
    /// <exception cref="InvalidOperationException">
    /// The batch or its run is not visible to the tenant, or the batch accepted nothing.
    /// </exception>
    Task<BatchMeteringOutcome> MeterAsync(Guid batchId, CancellationToken cancellationToken);
}

/// <summary>One accepted batch, with what its ledger row is keyed and dated by.</summary>
/// <param name="Id">The batch receipt.</param>
/// <param name="CreatedAt">When the batch was received.</param>
/// <param name="BillingKey">The key the batch's ledger row carries.</param>
/// <param name="Period">The <c>yyyy-MM</c> month the batch bills in: the UTC month of its receipt.</param>
public sealed record AcceptedBatch(Guid Id, DateTimeOffset CreatedAt, string BillingKey, string Period);

/// <summary>A keyset position over accepted batches, ordered by receipt time and then id.</summary>
/// <param name="CreatedAt">The receipt time of the last batch passed.</param>
/// <param name="Id">Its id, which breaks ties between batches received at the same instant.</param>
public sealed record AcceptedBatchCursor(DateTimeOffset CreatedAt, Guid Id);

/// <summary>What metering one batch did to the ledger.</summary>
public enum BatchMeteringOutcome
{
    /// <summary>The ledger row was written.</summary>
    Inserted,

    /// <summary>The ledger already held this very row.</summary>
    Duplicate,

    /// <summary>The billing key already holds a different payload, so nothing was written.</summary>
    Conflict,
}
