namespace Evidgate.Modules.Evidence.Infrastructure.Persistence;

/// <summary>
/// The metadata of one execution's context artifacts. The row's org is the tenant scope's, so RLS plus the explicit
/// org predicate keep another org's execution indistinguishable from an empty one.
/// </summary>
internal static class AttemptArtifactSql
{
    internal const int Limit = 64;

    internal const string List = """
        select a.id as "Id",
               a.kind as "Kind",
               a.state as "State",
               a.attempt_no as "AttemptNo",
               a.attempt_id as "AttemptId",
               a.checksum as "Checksum",
               a.created_at as "CreatedAt"
          from public.artifact a
         where a.org_id = @org_id
           and a.project_id = @project_id
           and a.run_id = @run_id
           and a.execution_key = @execution_key
           and a.kind in ('trace', 'dom_snapshot', 'a11y_snapshot')
         order by (a.attempt_no = @attempt_no) desc, a.attempt_no desc, a.created_at desc, a.id desc
         limit 64
        """;

    // List, once per wanted execution; the pairs travel as one jsonb text parameter.
    internal const string ListMany = """
        select w.execution_key as "ExecutionKey",
               w.attempt_no as "WantedAttemptNo",
               x.*
          from jsonb_to_recordset(@wanted::jsonb) as w(execution_key text, attempt_no int)
         cross join lateral (
            select a.id as "Id",
                   a.kind as "Kind",
                   a.state as "State",
                   a.attempt_no as "AttemptNo",
                   a.attempt_id as "AttemptId",
                   a.checksum as "Checksum",
                   a.created_at as "CreatedAt"
              from public.artifact a
             where a.org_id = @org_id
               and a.project_id = @project_id
               and a.run_id = @run_id
               and a.execution_key = w.execution_key
               and a.kind in ('trace', 'dom_snapshot', 'a11y_snapshot')
             order by (a.attempt_no = w.attempt_no) desc, a.attempt_no desc, a.created_at desc, a.id desc
             limit 64
         ) x
        """;
}
