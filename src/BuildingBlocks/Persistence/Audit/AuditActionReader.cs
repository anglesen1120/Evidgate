using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.BuildingBlocks.Persistence.Audit;

/// <summary>Import activity days and export row count of one org in a half-open UTC date window.</summary>
/// <param name="ImportDays">Distinct UTC days holding an <c>authoring.import</c> audit row.</param>
/// <param name="ExportRows">Count of <c>authoring.export</c> audit rows in the window.</param>
public sealed record AuditActionActivity(IReadOnlyList<DateOnly> ImportDays, long ExportRows);

/// <summary>Reads closed authoring audit actions of one org inside its open tenant scope.</summary>
public interface IAuditActionReader
{
    /// <summary>The import days and export row count of the half-open date window on the ambient scope.</summary>
    Task<AuditActionActivity> ReadAuthoringActivityAsync(
        Guid orgId,
        DateOnly windowStart,
        DateOnly windowEnd,
        CancellationToken cancellationToken);
}

/// <summary>
/// Dapper read over <c>public.audit_log</c> under RLS: it runs on the ambient tenant scope and answers
/// counts only, never a row's payload or metadata.
/// </summary>
public sealed class AuditActionReader(ITenantDb db) : IAuditActionReader
{
    private const string ImportDaysSql =
        """
        select distinct (created_at at time zone 'UTC')::date as day
          from public.audit_log
         where org_id = @org_id
           and action = 'authoring.import'
           and created_at >= @from_ts
           and created_at < @to_ts
         order by day
        """;

    private const string ExportCountSql =
        """
        select count(*)
          from public.audit_log
         where org_id = @org_id
           and action = 'authoring.export'
           and created_at >= @from_ts
           and created_at < @to_ts
        """;

    /// <inheritdoc />
    public async Task<AuditActionActivity> ReadAuthoringActivityAsync(
        Guid orgId,
        DateOnly windowStart,
        DateOnly windowEnd,
        CancellationToken cancellationToken)
    {
        var parameters = new
        {
            org_id = orgId,
            from_ts = new DateTimeOffset(windowStart.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
            to_ts = new DateTimeOffset(windowEnd.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
        };

        var days = await db.QueryAsync<DateTime>(ImportDaysSql, parameters, cancellationToken).ConfigureAwait(false);
        var exports = await db.ScalarAsync<long>(ExportCountSql, parameters, cancellationToken).ConfigureAwait(false);

        return new AuditActionActivity(days.Select(DateOnly.FromDateTime).ToList(), exports);
    }
}
