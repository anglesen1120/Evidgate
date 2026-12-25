namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The SQL of a hosted run request. Every statement runs in the caller's tenant transaction.</summary>
internal static class HostedRunSql
{
    internal const string InsertRequest = """
        insert into public.hosted_run_request
               (id, org_id, project_id, run_id, script_revision_id, script_id, content_hash, origin_id)
        values (@id, @org_id, @project_id, @run_id, @script_revision_id, @script_id, @content_hash, @origin_id)
        """;

    /// <summary>
    /// A job of no pool, which no customer agent's claim can select. It waits no longer than the run collects, so an
    /// unclaimed job never outlives its run's deadline.
    /// </summary>
    internal const string InsertJob = """
        insert into public.job
               (id, org_id, run_id, shard_id, executor, pool_id, capability_requirement, job_spec_hash, side_effecting,
                run_namespace, queue_timeout_at, attempt_count)
        select @id, r.org_id, r.id, 'shard-1', 'hosted', null, '{}'::jsonb, @job_spec_hash, true, @run_namespace,
               least(now() + (@queue_timeout_s::double precision * interval '1 second'), r.collection_deadline_at),
               1
          from public.run r
         where r.org_id = @org_id and r.id = @run_id
        """;
}
