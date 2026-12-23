namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>
/// The statements of the daily storage roll-up. All run in the tenant's own scope as the application role and name
/// <c>org_id</c> on every table, so row security is the boundary and the statements never see another tenant.
/// </summary>
internal static class StorageUsageSql
{
    /// <summary>The projects that hold at least one artifact row, which are the ones a roll-up visits.</summary>
    internal const string ProjectIds = """
        select distinct project_id
          from public.artifact
         where org_id = @org_id
         order by project_id
        """;

    /// <summary>The days of the window this project already has a row for.</summary>
    internal const string DoneDays = """
        select day
          from public.storage_usage_daily
         where org_id = @org_id
           and project_id = @project_id
           and day >= @from_day
           and day <= @to_day
        """;

    /// <summary>
    /// One project's closed day: bytes and objects held at the end of it, the day's byte-seconds, the day's rejected
    /// artifacts, and the earlier days' byte-seconds of the same month (the prior sum for the GB-month share).
    /// A ready artifact is held from its creation on; a pending_delete or deleted one until its last update; a
    /// rejected, pending_upload or uploaded one never, because no ready instant is recorded and guessing would over-bill.
    /// An artifact created before the day's end and leaving at or after midnight still counts at the end of the day.
    /// </summary>
    internal const string Measure = """
        with held as (
          select coalesce(a.bytes, 0) as bytes,
                 a.created_at,
                 case when a.state = 'ready' then null else a.updated_at end as released_at
            from public.artifact a
           where a.org_id = @org_id
             and a.project_id = @project_id
             and a.state in ('ready', 'pending_delete', 'deleted')
             and a.created_at < @day_end
             and (a.state = 'ready' or a.updated_at > @day_start)
        ),
        spans as (
          select h.bytes,
                 least(coalesce(h.released_at, @day_end), @day_end) as stops,
                 greatest(h.created_at, @day_start) as starts,
                 case when h.released_at is null or h.released_at >= @day_end then h.bytes else 0 end as end_bytes,
                 case when h.released_at is null or h.released_at >= @day_end then 1 else 0 end as end_objects
            from held h
        )
        select coalesce(sum(s.end_bytes), 0)::bigint as bytes_stored,
               coalesce(sum(s.end_objects), 0)::integer as objects,
               coalesce(sum(s.bytes * greatest(0, extract(epoch from (s.stops - s.starts)))), 0)::numeric as byte_seconds,
               (select count(*)::integer
                  from public.artifact f
                 where f.org_id = @org_id
                   and f.project_id = @project_id
                   and f.state = 'rejected'
                   and f.updated_at >= @day_start
                   and f.updated_at < @day_end) as artifact_failures,
               (select coalesce(sum(d.byte_seconds), 0)::numeric
                  from public.storage_usage_daily d
                 where d.org_id = @org_id
                   and d.project_id = @project_id
                   and d.day >= @month_start
                   and d.day < @day) as prior_byte_seconds
          from spans s
        """;

    /// <summary>
    /// The day's row, written once: a second writer (a retry or the other worker) inserts nothing and gets no id back,
    /// so only the first insert can meter the day. Egress stays null with its 'unavailable' default reason.
    /// </summary>
    internal const string Insert = """
        insert into public.storage_usage_daily
            (id, org_id, project_id, day, bytes_stored, objects, byte_seconds, gb_month, artifact_failures)
        values
            (@id, @org_id, @project_id, @day, @bytes_stored, @objects, @byte_seconds, @gb_month, @artifact_failures)
        on conflict (org_id, project_id, day) do nothing
        returning id
        """;
}
