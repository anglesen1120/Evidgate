using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>One project's measured closed day.</summary>
/// <param name="BytesStored">Bytes held at the end of the day.</param>
/// <param name="Objects">Artifacts held at the end of the day.</param>
/// <param name="ByteSeconds">The day's byte-seconds.</param>
/// <param name="ArtifactFailures">Artifacts rejected during the day.</param>
/// <param name="PriorByteSeconds">Byte-seconds of the earlier days of the same month.</param>
internal sealed record StorageUsageMeasure(
    long BytesStored,
    int Objects,
    decimal ByteSeconds,
    int ArtifactFailures,
    decimal PriorByteSeconds);

/// <summary>The day's row to insert.</summary>
/// <param name="Id">The row's id.</param>
/// <param name="OrgId">The tenant.</param>
/// <param name="ProjectId">The project.</param>
/// <param name="Day">The closed UTC day.</param>
/// <param name="BytesStored">Bytes held at the end of the day.</param>
/// <param name="Objects">Artifacts held at the end of the day.</param>
/// <param name="ByteSeconds">The day's byte-seconds.</param>
/// <param name="GbMonth">The day's GB-month share.</param>
/// <param name="ArtifactFailures">Artifacts rejected during the day.</param>
internal sealed record StorageUsageDailyRow(
    Guid Id,
    Guid OrgId,
    Guid ProjectId,
    DateOnly Day,
    long BytesStored,
    int Objects,
    decimal ByteSeconds,
    decimal GbMonth,
    int ArtifactFailures);

/// <summary>The roll-up's statements over the ambient tenant scope: reads see the tenant scope's own rows only.</summary>
internal sealed class StorageUsageStore(ITenantDb db)
{
    public Task<IReadOnlyList<Guid>> ProjectIdsAsync(Guid orgId, CancellationToken cancellationToken) =>
        db.QueryAsync<Guid>(StorageUsageSql.ProjectIds, new { org_id = orgId }, cancellationToken);

    public async Task<IReadOnlyList<DateOnly>> DoneDaysAsync(
        Guid orgId,
        Guid projectId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<DateTime>(
            StorageUsageSql.DoneDays,
            new { org_id = orgId, project_id = projectId, from_day = from, to_day = to },
            cancellationToken).ConfigureAwait(false);

        return [.. rows.Select(DateOnly.FromDateTime)];
    }

    public async Task<StorageUsageMeasure> MeasureAsync(
        Guid orgId,
        Guid projectId,
        DateOnly day,
        CancellationToken cancellationToken)
    {
        var start = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var parameters = new
        {
            org_id = orgId,
            project_id = projectId,
            day,
            day_start = new DateTimeOffset(start, TimeSpan.Zero),
            day_end = new DateTimeOffset(start.AddDays(1), TimeSpan.Zero),
            month_start = new DateOnly(day.Year, day.Month, 1),
        };

        return await db.QuerySingleOrDefaultAsync<StorageUsageMeasure>(StorageUsageSql.Measure, parameters, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("the storage usage measure returned no row");
    }

    public Task<Guid?> InsertAsync(StorageUsageDailyRow row, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<Guid?>(
            StorageUsageSql.Insert,
            new
            {
                id = row.Id,
                org_id = row.OrgId,
                project_id = row.ProjectId,
                day = row.Day,
                bytes_stored = row.BytesStored,
                objects = row.Objects,
                byte_seconds = row.ByteSeconds,
                gb_month = row.GbMonth,
                artifact_failures = row.ArtifactFailures,
            },
            cancellationToken);
}
