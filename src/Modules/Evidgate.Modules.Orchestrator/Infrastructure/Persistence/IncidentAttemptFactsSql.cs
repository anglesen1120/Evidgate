namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// One attempt's latest non-stale <c>test.finished</c> report that carries an error or a locator (a raw report's event
/// carries neither) plus the run's pinned revisions. Both text members come from that single row, so an error and a
/// locator can never be paired across two reports.
/// </summary>
internal static class IncidentAttemptFactsSql
{
    // The run's project is the scope check: an attempt of another project reads as absent. The event order matches
    // FailureFactsSql, which likewise skips a report without its value.
    internal const string Find = $"""
        select a.execution_key as "ExecutionKey",
               a.attempt_no as "AttemptNo",
               f.error_summary as "ErrorSummary",
               f.failed_locator as "FailedLocatorJson",
               r.suite_revision_id as "SuiteRevisionId",
               r.environment_revision_id as "EnvironmentRevisionId"
          from public.case_attempt a
          join public.run r on r.org_id = a.org_id and r.id = a.run_id
          left join lateral (
              select {EventExtSql.Members} ->> 'error_summary' as error_summary,
                     {EventExtSql.Members} ->> 'failed_locator' as failed_locator
                from public.event e
               where e.org_id = a.org_id and e.run_id = a.run_id and e.execution_key = a.execution_key
                 and e.attempt_no = a.attempt_no and e.type = 'test.finished' and not e.stale
                 and ({EventExtSql.Members} ->> 'error_summary' is not null
                      or {EventExtSql.Members} ->> 'failed_locator' is not null)
               order by e.received_at desc, e.sequence desc
               limit 1
          ) f on true
         where a.org_id = @org_id
           and r.project_id = @project_id
           and a.run_id = @run_id
           and a.id = @attempt_id
        """;

    // The ids travel as one jsonb text parameter because the tenant Dapper path refuses array parameters.
    internal const string Numbers = """
        select a.id as "AttemptId", a.attempt_no as "AttemptNo"
          from public.case_attempt a
          join public.run r on r.org_id = a.org_id and r.id = a.run_id
         where a.org_id = @org_id
           and r.project_id = @project_id
           and a.run_id = @run_id
           and a.id in (select value::uuid from jsonb_array_elements_text(@attempt_ids::jsonb))
        """;
}
