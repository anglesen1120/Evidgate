namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>
/// The statements of the run's report list: one keyset page of its stored reports, newest first.
/// </summary>
/// <remarks>
/// Row level security is forced on raw_report, artifact and raw_report_reprocess. Its org predicate and the run
/// predicate are the prefix of <c>raw_report_run_idx</c>. No statement selects a checksum, an object key or a file
/// name. The artifact join is the comparison read's, so a listed report is one that route answers for.
/// </remarks>
internal static class RunReportListSql
{
    private const string Columns = """
        rr.id,
               rr.artifact_id,
               rr.producer_kind,
               rr.parser_id,
               rr.parser_version,
               rr.outcome,
               rr.reason,
               exists (select 1
                         from public.raw_report_reprocess rp
                        where rp.org_id = rr.org_id
                          and rp.id = rr.id) as reprocessed,
               rr.created_at
        """;

    private const string Source = """
        public.raw_report rr
          join public.artifact a
            on a.org_id = rr.org_id
           and a.id = rr.artifact_id
           and a.run_id = rr.run_id
        """;

    /// <summary>The newest reports of the run.</summary>
    internal const string FirstPage = $"""
        select {Columns}
          from {Source}
         where rr.run_id = @run_id
         order by rr.created_at desc, rr.id desc
         limit @limit
        """;

    /// <summary>The reports older than the decoded keyset position.</summary>
    internal const string NextPage = $"""
        select {Columns}
          from {Source}
         where rr.run_id = @run_id
           and (rr.created_at, rr.id) < (@cursor_created_at, @cursor_id)
         order by rr.created_at desc, rr.id desc
         limit @limit
        """;
}
