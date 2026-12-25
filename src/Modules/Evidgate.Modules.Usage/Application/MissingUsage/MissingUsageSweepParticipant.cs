using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Usage.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Usage.Application.MissingUsage;

/// <summary>
/// Bills the accepted batches whose usage message was lost. It walks the tenant's accepted batches forward from a
/// stored position and meters each one the ledger has no row for, on the dispatcher's tenant transaction: a failure
/// rolls back every row and the position with them, so no batch is passed over unbilled and unreported.
/// </summary>
internal sealed partial class MissingUsageSweepParticipant(
    IAcceptedBatchMetering metering,
    MissingUsageSweepStore store,
    IAuditTrail audit,
    ITenantDb db,
    ITenantScopeAccessor scopes,
    TimeProvider time,
    ILogger<MissingUsageSweepParticipant> logger) : IConsistencySweepParticipant
{
    internal const string Action = "usage.missing_recorded";
    internal const string ObjectType = "usage_ledger";

    internal const int PageSize = 1000;
    internal const int MaxPages = 20;
    // Each repair holds its run row share-locked and opens a savepoint until the pass commits, so one pass stays
    // small: run transitions wait on those locks, and PostgreSQL caches 64 subtransactions per backend.
    internal const int MaxRepairs = 50;

    // How far back a batch is still looked for: the month before the current one is the oldest that is normally open.
    private const int OpenMonthsBack = 1;

    // A batch younger than this may still have its usage message on the way.
    private static readonly TimeSpan SettleAge = TimeSpan.FromHours(1);

    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <inheritdoc />
    public string Name => "missing_usage";

    /// <inheritdoc />
    public async Task<int> SweepAsync(Guid orgId, CancellationToken cancellationToken)
    {
        await store.LockAsync(orgId, cancellationToken).ConfigureAwait(false);

        var now = time.GetUtcNow();
        var start = await StartAsync(orgId, now, cancellationToken).ConfigureAwait(false);
        var (position, repaired) = await WalkAsync(orgId, start, now - SettleAge, cancellationToken)
            .ConfigureAwait(false);

        if (position != start)
        {
            await store.SaveCursorAsync(orgId, position, cancellationToken).ConfigureAwait(false);
        }

        if (repaired > 0)
        {
            await AuditAsync(orgId, repaired, cancellationToken).ConfigureAwait(false);
        }

        return repaired;
    }

    private async Task<AcceptedBatchCursor> StartAsync(
        Guid orgId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var thisMonth = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var floor = new AcceptedBatchCursor(thisMonth.AddMonths(-OpenMonthsBack), Guid.Empty);
        var stored = await store.ReadCursorAsync(orgId, cancellationToken).ConfigureAwait(false);

        return stored is null || stored.CreatedAt < floor.CreatedAt ? floor : stored;
    }

    // The position only ever passes a batch that was found billed or was dealt with here.
    private async Task<(AcceptedBatchCursor Position, int Repaired)> WalkAsync(
        Guid orgId,
        AcceptedBatchCursor position,
        DateTimeOffset createdBefore,
        CancellationToken cancellationToken)
    {
        var repaired = 0;
        // An answer holds until commit: an open month stays locked and an issued one never reopens.
        var issuedMonths = new Dictionary<string, bool>(StringComparer.Ordinal);

        for (var pages = 0; pages < MaxPages && repaired < MaxRepairs; pages++)
        {
            var page = await metering.ListAsync(position, createdBefore, PageSize, cancellationToken)
                .ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            var billed = await store
                .ReadBilledKeysAsync(orgId, [.. page.Select(batch => batch.BillingKey)], cancellationToken)
                .ConfigureAwait(false);

            foreach (var batch in page)
            {
                if (!billed.Contains(batch.BillingKey))
                {
                    if (repaired == MaxRepairs)
                    {
                        break;
                    }

                    if (!issuedMonths.TryGetValue(batch.Period, out var issued))
                    {
                        issued = await store.IsPeriodIssuedAsync(orgId, batch.Period, cancellationToken)
                            .ConfigureAwait(false);
                        issuedMonths.Add(batch.Period, issued);
                    }

                    repaired += await RepairAsync(orgId, batch, issued, cancellationToken).ConfigureAwait(false);
                }

                position = new AcceptedBatchCursor(batch.CreatedAt, batch.Id);
            }

            if (page.Count < PageSize)
            {
                break;
            }
        }

        return (position, repaired);
    }

    /// <summary>Meters one unbilled batch; answers 1 when it wrote the ledger row.</summary>
    private async Task<int> RepairAsync(
        Guid orgId,
        AcceptedBatch batch,
        bool periodIssued,
        CancellationToken cancellationToken)
    {
        // An issued month is closed: the insert guard would move the row into an open month and bill it there.
        if (periodIssued)
        {
            LogPeriodClosed(batch.Id, orgId, batch.Period);
            CountUnbilled(EvidgateTelemetry.UnbilledPeriodClosed);
            return 0;
        }

        var outcome = await metering.MeterAsync(batch.Id, cancellationToken).ConfigureAwait(false);
        if (outcome == BatchMeteringOutcome.Conflict)
        {
            LogConflict(batch.Id, orgId, batch.Period);
            CountUnbilled(EvidgateTelemetry.UnbilledConflict);
        }

        return outcome == BatchMeteringOutcome.Inserted ? 1 : 0;
    }

    private void CountUnbilled(string reason) =>
        scopes.Require().AfterCommit(() => EvidgateTelemetry.RecordUsageUnbilledBatch(reason));

    private async Task AuditAsync(Guid orgId, int repaired, CancellationToken cancellationToken)
    {
        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject(
            ObjectType,
            orgId.ToString("D"),
            Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["count"] = repaired.ToString(CultureInfo.InvariantCulture),
            }));
        audit.Record(Action, SystemActor);
        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(
        EventId = 2493,
        Level = LogLevel.Warning,
        Message = "Accepted batch {BatchId} of organization {OrgId} has no ledger row and its month {Period} is issued; it is not billed")]
    private partial void LogPeriodClosed(Guid batchId, Guid orgId, string period);

    [LoggerMessage(
        EventId = 2494,
        Level = LogLevel.Warning,
        Message = "Accepted batch {BatchId} of organization {OrgId} in {Period} conflicts with the ledger row under its billing key; it is not billed")]
    private partial void LogConflict(Guid batchId, Guid orgId, string period);
}
