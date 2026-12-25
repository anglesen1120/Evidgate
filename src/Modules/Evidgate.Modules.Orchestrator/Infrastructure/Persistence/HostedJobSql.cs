namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The SQL that ends hosted jobs no claim will reach; no agent pool's claim ever looks at them.</summary>
internal static class HostedJobSql
{
    // A job another writer holds is skipped and seen again on the next fire.
    internal const string EndOverdue = """
        with due as (
            select j.id, j.run_id
              from public.job j
             where j.org_id = @org_id and j.executor = 'hosted' and j.state = 'queued' and j.queue_timeout_at <= now()
             order by j.queue_timeout_at, j.id
             limit @batch
               for update skip locked
        )
        update public.job j set state = 'unschedulable'
          from due d
          join public.run r on r.org_id = @org_id and r.id = d.run_id
         where j.org_id = @org_id and j.id = d.id
        returning j.id as "JobId", j.run_id as "RunId", r.project_id as "ProjectId"
        """;
}
