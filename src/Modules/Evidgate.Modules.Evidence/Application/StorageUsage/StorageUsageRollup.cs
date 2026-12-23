using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;
using Evidgate.Modules.Usage.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Evidence.Application.StorageUsage;

/// <summary>
/// Measures one project's missing closed days, oldest first, and stores each day together with its ledger entry in one
/// tenant transaction. The daily row is the guard: only the transaction that inserts it meters the day, so a retry or
/// a second worker converges to one row and one ledger row. Runs without a consumer-held scope.
/// </summary>
/// <param name="scopes">Opens one short tenant transaction per day.</param>
/// <param name="store">The roll-up's statements.</param>
/// <param name="serviceScopes">Resolves the scoped ledger inside each day's attempt.</param>
/// <param name="clock">Gives the closed-day window: today and later are never measured.</param>
internal sealed class StorageUsageRollup(
    ITenantScopeFactory scopes,
    StorageUsageStore store,
    IServiceScopeFactory serviceScopes,
    TimeProvider clock)
{
    public async Task RunAsync(Guid orgId, Guid projectId, CancellationToken cancellationToken)
    {
        var window = StorageUsageMath.Window(clock.GetUtcNow());
        try
        {
            var done = await DoneDaysAsync(orgId, projectId, window, cancellationToken).ConfigureAwait(false);
            foreach (var day in window)
            {
                if (!done.Contains(day))
                {
                    await RollUpDayAsync(orgId, projectId, day, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            EvidgateTelemetry.RecordStorageRollupFailure();
            throw;
        }
    }

    private async Task<HashSet<DateOnly>> DoneDaysAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<DateOnly> window,
        CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId, readOnlyTransaction: true, cancellationToken).ConfigureAwait(false);
        var days = await store.DoneDaysAsync(orgId, projectId, window[0], window[^1], cancellationToken).ConfigureAwait(false);
        return [.. days];
    }

    private async Task RollUpDayAsync(Guid orgId, Guid projectId, DateOnly day, CancellationToken cancellationToken)
    {
        long bytes = 0;
        int objects = 0;
        await using var attempt = serviceScopes.CreateAsyncScope();
        var ledger = attempt.ServiceProvider.GetRequiredService<IUsageLedger>();

        await using (var scope = await scopes
            .BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken).ConfigureAwait(false))
        {
            var measure = await store.MeasureAsync(orgId, projectId, day, cancellationToken).ConfigureAwait(false);
            var gbMonth = StorageUsageMath.GbMonth(
                measure.PriorByteSeconds,
                measure.ByteSeconds,
                DateTime.DaysInMonth(day.Year, day.Month));
            var row = new StorageUsageDailyRow(
                Guid.CreateVersion7(),
                orgId,
                projectId,
                day,
                measure.BytesStored,
                measure.Objects,
                measure.ByteSeconds,
                gbMonth,
                measure.ArtifactFailures);

            if (await store.InsertAsync(row, cancellationToken).ConfigureAwait(false) is null)
            {
                // Another attempt inserted this day first; the rollback on dispose leaves nothing of this one.
                return;
            }

            if (gbMonth > 0)
            {
                await RecordLedgerAsync(ledger, orgId, projectId, day, gbMonth, cancellationToken).ConfigureAwait(false);
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            bytes = measure.BytesStored;
            objects = measure.Objects;
        }

        EvidgateTelemetry.RecordStorageUsage(bytes, objects);
    }

    private static async Task RecordLedgerAsync(
        IUsageLedger ledger,
        Guid orgId,
        Guid projectId,
        DateOnly day,
        decimal gbMonth,
        CancellationToken cancellationToken)
    {
        var occurredAt = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), TimeSpan.Zero);
        var entry = new UsageEntryInput(
            StorageUsageMath.BillingKey(orgId, projectId, day),
            UsageMetric.ArtifactGbMonth,
            projectId,
            gbMonth,
            StorageUsageMath.Unit,
            StorageUsageMath.Period(day),
            occurredAt);
        var result = await ledger
            .RecordAsync(new RecordUsageBatchRequest([entry]), cancellationToken)
            .ConfigureAwait(false);
        if (result.Conflicts.Count > 0)
        {
            throw new InvalidOperationException(
                "the storage usage ledger key already holds a different payload; the day's row is rolled back");
        }
    }
}
