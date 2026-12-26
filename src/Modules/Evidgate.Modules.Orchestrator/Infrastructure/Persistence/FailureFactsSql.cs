namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

internal static class FailureFactsSql
{
    // The run's project is the scope check: an attempt of another project reads as absent. A raw report's event
    // carries no error text, so only a report that has one can speak, however late it arrived.
    internal const string Attempt = $"""
        select a.normalized_status, a.case_id as test_case_id, t.name as case_name,
               (select {EventExtSql.Members} ->> 'error_summary'
                  from public.event e
                 where e.org_id = a.org_id and e.run_id = a.run_id and e.execution_key = a.execution_key
                   and e.attempt_no = a.attempt_no and e.type = 'test.finished' and not e.stale
                   and {EventExtSql.Members} ->> 'error_summary' is not null
                 order by e.received_at desc, e.sequence desc
                 limit 1) as failure_message,
               env.name as environment_name,
               coalesce(
                   (select string_agg(distinct l.name, ', ' order by l.name)
                      from public.release_run b
                      join public.release l on l.org_id = b.org_id and l.id = b.release_id
                     where b.org_id = r.org_id and b.run_id = r.id and l.project_id = r.project_id),
                   r.test_commit) as build_label
          from public.case_attempt a
          join public.run r on r.org_id = a.org_id and r.id = a.run_id
          join public.test_case t on t.org_id = a.org_id and t.id = a.case_id
          left join public.environment_revision v
            on v.org_id = r.org_id and v.id = r.environment_revision_id
          left join public.environment env on env.org_id = v.org_id and env.id = v.environment_id
         where a.org_id = @org_id
           and r.project_id = @project_id
           and a.run_id = @run_id
           and a.execution_key = @execution_key
           and a.attempt_no = @attempt_no
        """;

    internal const string Labels = """
        select (select env.name
                  from public.environment_revision v
                  join public.environment env on env.org_id = v.org_id and env.id = v.environment_id
                 where v.org_id = @org_id and v.project_id = @project_id
                   and v.id = @environment_revision_id) as environment_name,
               (select l.name
                  from public.release l
                 where l.org_id = @org_id and l.project_id = @project_id and l.id = @release_id) as release_name
        """;
}

internal sealed class FailedAttemptRow
{
    public string NormalizedStatus { get; set; } = string.Empty;

    public Guid TestCaseId { get; set; }

    public string CaseName { get; set; } = string.Empty;

    public string? FailureMessage { get; set; }

    public string? EnvironmentName { get; set; }

    public string? BuildLabel { get; set; }
}

internal sealed class RunLabelsRow
{
    public string? EnvironmentName { get; set; }

    public string? ReleaseName { get; set; }
}
