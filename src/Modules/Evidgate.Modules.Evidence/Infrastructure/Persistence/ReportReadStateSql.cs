namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>
/// The idempotency keys of the outbox rows a ready artifact's parse work is scheduled under. The completion writes them
/// and <see cref="ReportReadStateSql"/> looks them up, so both take the text from here.
/// </summary>
internal static class ParseTaskKeys
{
    internal const string Prefix = "evidence:artifact:";

    internal const string CheckSuffix = ":parse";

    internal const string ReportSuffix = ":raw_report_parse";

    internal static string Check(Guid artifactId) => $"{Prefix}{artifactId:D}{CheckSuffix}";

    internal static string Report(Guid artifactId) => $"{Prefix}{artifactId:D}{ReportSuffix}";
}

internal static class ReportReadStateSql
{
    /// <summary>
    /// Every raw report of one run whose parse was scheduled, in the order the uploads completed (the outbox id is
    /// time-ordered). A report scheduled while parsing is off has no row, so it is not listed. The two keyed lookups go
    /// through the barrier view's unique index, one probe each.
    /// </summary>
    internal const string SelectScheduledReports = $"""
        select a.id as artifact_id,
               a.execution_key,
               a.attempt_no,
               a.state = 'rejected' as rejected,
               coalesce(p.dispatched_at is null or p.task_state in ('queued', 'active', 'retry'), false)
                 or coalesce(c.open, false) as pending,
               coalesce(p.task_state = 'dead_letter', false) as gave_up,
               r.read,
               r.mapped_cases,
               r.unsupported,
               r.malformed
        from public.artifact a
        cross join lateral (
          select o.id, o.dispatched_at, o.task_state
          from public.outbox_task_in_scope o
          where o.org_id = a.org_id
            and o.idempotency_key = '{ParseTaskKeys.Prefix}' || a.id::text || '{ParseTaskKeys.ReportSuffix}'
          limit 1) p
        left join lateral (
          select o.dispatched_at is null or o.task_state in ('queued', 'active', 'retry') as open
          from public.outbox_task_in_scope o
          where o.org_id = a.org_id
            and o.idempotency_key = '{ParseTaskKeys.Prefix}' || a.id::text || '{ParseTaskKeys.CheckSuffix}'
          limit 1) c on true
        cross join lateral (
          select coalesce(bool_or(x.outcome in ('mapped', 'partial')), false) as read,
                 coalesce(bool_or(x.outcome in ('mapped', 'partial') and x.observed_tests > 0), false) as mapped_cases,
                 coalesce(bool_or(x.outcome = 'unsupported'), false) as unsupported,
                 coalesce(bool_or(x.outcome = 'malformed'), false) as malformed
          from public.raw_report x
          where x.org_id = a.org_id and x.artifact_id = a.id) r
        where a.org_id = @org_id
          and (@project_id::uuid is null or a.project_id = @project_id::uuid)
          and a.run_id = @run_id
          and a.kind = 'raw_report'
          and a.state in ('ready', 'rejected')
        order by p.id
        limit @max_rows
        """;
}
