namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The SQL of agent jobs: the pool lookup and the one job insert. Every statement filters <c>org_id</c>.</summary>
internal static class AgentRunSql
{
    /// <summary>
    /// The pool a run's agent member names, with whether its profile lists the run's project. RLS makes another
    /// tenant's pool invisible; the <c>org_id</c> filter and the project membership check are the caller's
    /// <c>agent_pool_unknown</c> answer. The stored text is read as-is so the caller can refuse an unreadable profile.
    /// </summary>
    internal const string PoolByKey = """
        select p.id,
               p.state,
               p.capability::text as capability,
               p.execution_profile::text as execution_profile,
               exists (select 1
                         from public.agent_pool_project m
                        where m.org_id = p.org_id
                          and m.pool_id = p.id
                          and m.project_id = @project_id) as project_listed
          from public.agent_pool p
         where p.org_id = @org_id
           and p.pool_key = @pool_key
        """;

    /// <summary>The same row as <see cref="PoolByKey"/> for a rerun, addressed by the source job's pool id.</summary>
    internal const string PoolById = """
        select p.id,
               p.state,
               p.capability::text as capability,
               p.execution_profile::text as execution_profile,
               exists (select 1
                         from public.agent_pool_project m
                        where m.org_id = p.org_id
                          and m.pool_id = p.id
                          and m.project_id = @project_id) as project_listed
          from public.agent_pool p
         where p.org_id = @org_id
           and p.id = @pool_id
        """;

    /// <summary>
    /// One queued job for the run, in the transaction that wrote the run: the queue deadline is the earlier of the
    /// pool's queue timeout and the run's collection deadline, both on the database clock. A missing run inserts
    /// nothing, so the caller's affected-row check refuses it.
    /// </summary>
    internal const string InsertJob = """
        insert into public.job
               (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, side_effecting,
                run_namespace, queue_timeout_at, attempt_count)
        select @id, r.org_id, r.id, 'shard-1', @pool_id,
               @capability_requirement::jsonb, @job_spec_hash, @side_effecting, @run_namespace,
               least(now() + (@queue_timeout_s::double precision * interval '1 second'), r.collection_deadline_at),
               1
          from public.run r
         where r.org_id = @org_id and r.id = @run_id
        """;
}

/// <summary>One agent pool row as <see cref="AgentRunSql"/> returns it.</summary>
internal sealed class AgentPoolRow
{
    public Guid Id { get; set; }

    public string State { get; set; } = string.Empty;

    public string Capability { get; set; } = string.Empty;

    public string? ExecutionProfile { get; set; }

    public bool ProjectListed { get; set; }
}
