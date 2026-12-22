namespace Evidgate.Modules.Authoring.Infrastructure.Persistence;

/// <summary>The statements on <c>test_report_share</c>; every one names the organization, the project and the report.</summary>
internal static class TestReportShareSql
{
    /// <summary>Whether the report exists in this project; the share routes answer a missing report with the report GET's 404.</summary>
    internal const string ReportExists = """
        select 1 from public.test_report
         where org_id = @org_id and project_id = @project_id and id = @id
        """;

    /// <summary>
    /// Issues one link. The expiry is computed by the database from its own clock, so a client or replica clock
    /// never decides the lifetime, and the stored row holds the prefix and hash, never the token.
    /// </summary>
    internal const string Insert = """
        insert into public.test_report_share
          (id, org_id, project_id, report_id, prefix, token_hmac, pepper_version, expires_at, created_by)
        values
          (@id, @org_id, @project_id, @report_id, @prefix, @token_hmac, @pepper_version,
           now() + make_interval(days => @expires_in_days), @created_by)
        returning created_at, expires_at
        """;

    /// <summary>One newest-first page of a report's links, with the derived status (revoked wins over expired).</summary>
    internal const string List = """
        select id, created_at, expires_at, revoked_at,
               case
                 when revoked_at is not null then 'revoked'
                 when expires_at <= now() then 'expired'
                 else 'active'
               end as status
          from public.test_report_share
         where org_id = @org_id and project_id = @project_id and report_id = @report_id
           and (@after_created_at::timestamptz is null
                or (created_at, id) < (@after_created_at::timestamptz, @after_id::uuid))
         order by created_at desc, id desc
         limit @limit
        """;

    /// <summary>
    /// Revokes one link of this report; reports whether the row exists and whether this call changed it, so a repeat
    /// revoke writes nothing and the handler suppresses its audit row.
    /// </summary>
    internal const string Revoke = """
        with target as (
          select id, revoked_at from public.test_report_share
           where org_id = @org_id and project_id = @project_id and report_id = @report_id and id = @id
        ), updated as (
          update public.test_report_share s
             set revoked_at = now()
            from target t
           where s.id = t.id and s.revoked_at is null
           returning s.id
        )
        select exists (select 1 from target) as found, exists (select 1 from updated) as changed
        """;

    /// <summary>
    /// The one authoritative revoke/expiry check of a public read: the share must be unrevoked and strictly before its
    /// expiry (exactly at expiry is refused), and it must belong to the resolved organization and project. A deleted
    /// project or organization ends its links, as it ends the private report routes.
    /// </summary>
    internal const string ReadShared = """
        select s.token_hmac, s.pepper_version, s.expires_at,
               r.scope_kind, r.language, r.created_at, r.schema_version,
               r.sections::text as sections, r.payload::text as payload
          from public.test_report_share s
          join public.test_report r
            on r.org_id = s.org_id and r.project_id = s.project_id and r.id = s.report_id
          join public.project p
            on p.org_id = s.org_id and p.id = s.project_id and p.status <> 'deleted'
          join public.organization o
            on o.id = s.org_id and o.status <> 'deleted'
         where s.org_id = @org_id and s.project_id = @project_id and s.id = @id
           and s.revoked_at is null
           and s.expires_at > now()
        """;
}
