namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The statements about hosted jobs; no agent pool's claim ever looks at them.</summary>
internal static class HostedJobSql
{
    // The share lock on the run makes a cancel either wait for this claim or hide the run's jobs from it.
    internal const string LockQueued = """
        select j.run_id as "RunId", r.project_id as "ProjectId", j.job_spec_hash as "JobSpecHash"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where j.org_id = @org_id and j.id = @job_id and j.executor = 'hosted' and j.state = 'queued'
           and (j.queue_timeout_at is null or j.queue_timeout_at > now())
           and r.state not in ('complete', 'incomplete', 'canceled')
           and exists (select 1 from public.organization o where o.id = j.org_id and o.status = 'active')
           for update of j skip locked
           for share of r skip locked
        """;

    // The lease this worker already holds under the same claim key: a claim whose answer was lost.
    internal const string HeldByKey = """
        select l.id as "LeaseId", l.epoch as "Epoch", l.expires_at as "ExpiresAt",
               j.execution_timeout_at as "ExecutionTimeoutAt", j.run_id as "RunId", r.project_id as "ProjectId",
               j.job_spec_hash as "JobSpecHash"
          from public.job_lease l
          join public.job j on j.org_id = l.org_id and j.id = l.job_id and j.epoch = l.epoch
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
         where l.org_id = @org_id and l.job_id = @job_id and l.hosted_worker_id = @worker_id
           and l.claim_key = @claim_key and l.outcome = 'active' and l.expires_at > now()
        """;

    /// <summary>The script revision the run's hosted request pinned.</summary>
    internal const string Request = """
        select script_revision_id as "ScriptRevisionId", script_id as "ScriptId", content_hash as "ContentHash"
          from public.hosted_run_request
         where org_id = @org_id and run_id = @run_id
        """;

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
