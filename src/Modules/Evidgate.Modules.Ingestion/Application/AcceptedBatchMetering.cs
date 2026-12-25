using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Usage.Contracts;

namespace Evidgate.Modules.Ingestion.Application;

/// <summary>
/// The one builder of an accepted batch's ledger entry, shared by the metering task and by whoever repairs a lost one.
/// The quantity, the project and the month all come from the database, never from a message, so two callers cannot
/// build two payloads for one billing key. The entry bills quantity = the accepted count in the month the batch was
/// received; the repeat guard is the ledger's unique <c>(org_id, billing_key)</c>.
/// </summary>
internal sealed class AcceptedBatchMetering(
    IMeterEventBatchReader batches,
    IRunEventScope runs,
    IUsageLedger ledger,
    ITenantScopeAccessor scopes) : IAcceptedBatchMetering
{
    private const string BatchUnit = "batch";

    /// <inheritdoc />
    public async Task<IReadOnlyList<AcceptedBatch>> ListAsync(
        AcceptedBatchCursor after,
        DateTimeOffset createdBefore,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(after);

        var rows = await batches
            .ListAcceptedAsync(scopes.Require().OrgId, after, createdBefore, limit, cancellationToken)
            .ConfigureAwait(false);

        return
        [
            .. rows.Select(row => new AcceptedBatch(
                row.Id,
                row.CreatedAt,
                UsageBatchAcceptedContract.BillingKey(row.Id),
                PeriodOf(row.CreatedAt))),
        ];
    }

    /// <inheritdoc />
    public Task<BatchMeteringOutcome> MeterAsync(Guid batchId, CancellationToken cancellationToken) =>
        MeterAsync(batchId, claimedQuantity: null, cancellationToken);

    /// <summary>Meters one batch, refusing a message whose claimed count disagrees with the stored receipt.</summary>
    internal async Task<BatchMeteringOutcome> MeterAsync(
        Guid batchId,
        int? claimedQuantity,
        CancellationToken cancellationToken)
    {
        var orgId = scopes.Require().OrgId;
        var batch = await batches.ReadAsync(orgId, batchId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"the event batch {batchId} is not visible to this tenant");

        var claimed = claimedQuantity ?? batch.Accepted;
        if (batch.Accepted <= 0 || claimed != batch.Accepted)
        {
            throw new InvalidOperationException(
                $"the event batch {batchId} metered {claimed} against {batch.Accepted} accepted events");
        }

        var run = await runs.ReadAsync(batch.RunId, [], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"the run of event batch {batchId} is not visible to this tenant");

        var occurredAt = batch.CreatedAt.ToUniversalTime();
        var entry = new UsageEntryInput(
            UsageBatchAcceptedContract.BillingKey(batchId),
            UsageMetric.Results,
            run.ProjectId,
            batch.Accepted,
            BatchUnit,
            PeriodOf(occurredAt),
            occurredAt);

        var result = await ledger
            .RecordAsync(new RecordUsageBatchRequest([entry]), cancellationToken)
            .ConfigureAwait(false);

        if (result.Conflicts.Contains(entry.BillingKey, StringComparer.Ordinal))
        {
            return BatchMeteringOutcome.Conflict;
        }

        return result.Inserted.Contains(entry.BillingKey, StringComparer.Ordinal)
            ? BatchMeteringOutcome.Inserted
            : BatchMeteringOutcome.Duplicate;
    }

    private static string PeriodOf(DateTimeOffset receivedAt) =>
        receivedAt.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}
