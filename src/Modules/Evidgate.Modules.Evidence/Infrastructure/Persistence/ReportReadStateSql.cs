using Evidgate.Modules.Orchestrator.Contracts;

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
    /// Every raw report of one run whose parse was scheduled, or that was refused at completion, in the order the uploads
    /// completed or were refused, so a report that completed before a refusal never passes for its replacement. A report
    /// the secret scan or retention removed stays listed, so one removed before it was read is still unread. A refused
    /// HTML page is left out unless it was not one: a page never carried results. The two keyed lookups go through the
    /// barrier view's unique index.
    /// </summary>
    internal const string SelectScheduledReports = $"""
        select a.id as artifact_id,
               a.execution_key,
               a.attempt_no,
               a.state = 'rejected' as rejected,
               coalesce(p.id is not null
                   and (p.dispatched_at is null or p.task_state in ('queued', 'active', 'retry')), false)
                 or coalesce(c.open, false) as pending,
               coalesce(p.task_state = 'dead_letter', false) as gave_up,
               r.read,
               r.mapped_cases,
               r.named_unsupported,
               r.unsupported_reason,
               r.malformed,
               m.html
        from public.artifact a
        join public.run ru on ru.org_id = a.org_id and ru.id = a.run_id
        cross join lateral (
          select coalesce(lower(btrim(split_part(a.media_type, ';', 1))) = 'text/html', false) as html) m
        left join lateral (
          select o.id, o.dispatched_at, o.task_state
          from public.outbox_task_in_scope o
          where o.org_id = a.org_id
            and o.idempotency_key = '{ParseTaskKeys.Prefix}' || a.id::text || '{ParseTaskKeys.ReportSuffix}'
          limit 1) p on true
        left join lateral (
          select o.dispatched_at is null or o.task_state in ('queued', 'active', 'retry') as open
          from public.outbox_task_in_scope o
          where o.org_id = a.org_id
            and o.idempotency_key = '{ParseTaskKeys.Prefix}' || a.id::text || '{ParseTaskKeys.CheckSuffix}'
          limit 1) c on true
        cross join lateral (
          select coalesce(bool_or(x.outcome in ('mapped', 'partial')), false) as read,
                 coalesce(bool_or(x.outcome in ('mapped', 'partial') and x.observed_tests > 0), false) as mapped_cases,
                 coalesce(bool_or(x.outcome = 'unsupported' and x.reason = 'unknown_producer_kind'), false)
                   as named_unsupported,
                 max(x.reason) filter (where x.outcome = 'unsupported') as unsupported_reason,
                 coalesce(bool_or(x.outcome = 'malformed'), false) as malformed
          from public.raw_report x
          where x.org_id = a.org_id and x.artifact_id = a.id) r
        where a.org_id = @org_id
          and (@project_id::uuid is null or a.project_id = @project_id::uuid)
          and a.run_id = @run_id
          and a.kind = 'raw_report'
          and a.state in ('ready', 'rejected', 'pending_delete', 'deleted')
          and (not @counted_only or not {RunAdmissionPolicy.RequestedAfterLateWindowSql})
          and (p.id is not null
               or (a.state = 'rejected' and a.failure_code is distinct from 'upload_expired'
                   and (not m.html or a.failure_code = 'media_type_mismatch')))
        order by coalesce(uuid_extract_timestamp(p.id), a.updated_at), a.id
        limit @max_rows
        """;
}
