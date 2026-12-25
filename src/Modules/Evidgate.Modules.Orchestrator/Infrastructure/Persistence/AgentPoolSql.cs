namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The statements of the agent pool routes, each scoped by <c>org_id</c> on top of row level security.</summary>
internal static class AgentPoolSql
{
    /// <summary>A stored profile is answered with its project list, which lives in rows of its own.</summary>
    private const string Columns = """
        id, pool_key, concurrency_cap, capability::text as capability, state,
        case when execution_profile is null then null else jsonb_set(execution_profile, '{project_ids}', coalesce(
            (select jsonb_agg(m.project_id order by m.project_id)
               from public.agent_pool_project m
              where m.org_id = agent_pool.org_id and m.pool_id = agent_pool.id), '[]'::jsonb))::text
        end as execution_profile,
        version, created_at, updated_at
        """;

    /// <summary>
    /// Held to the end of the transaction, so creates of one organization count and insert one after another.
    /// </summary>
    internal const string LockCreates = "select pg_advisory_xact_lock(7421, hashtext(@org_id::text))";

    internal const string Count = "select count(*) from public.agent_pool where org_id = @org_id";

    internal const string Insert = """
        insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability, execution_profile)
        values (@id, @org_id, @pool_key, @concurrency_cap, @capability::jsonb, @execution_profile::jsonb)
        on conflict (org_id, pool_key) do nothing
        returning id
        """;

    /// <summary>A change that brings a profile but no capability is judged against the stored one, under the row's lock.</summary>
    internal const string LockCapability = """
        select capability::text as capability, version
          from public.agent_pool
         where org_id = @org_id and id = @id
           for no key update
        """;

    /// <summary>The position of the first listed project that is not a live project of the organization.</summary>
    internal const string UnknownProject = """
        select (listed.position - 1)::int
          from jsonb_array_elements_text(@projects::jsonb) with ordinality listed(id, position)
         where not exists (select 1 from public.project p
                            where p.org_id = @org_id and p.id = listed.id::uuid and p.status <> 'deleted')
         order by listed.position
         limit 1
        """;

    internal const string ClearProjects =
        "delete from public.agent_pool_project where org_id = @org_id and pool_id = @id";

    internal const string AddProjects = """
        insert into public.agent_pool_project (id, org_id, pool_id, project_id)
        select uuidv7(), @org_id, @id, listed.id::uuid
          from jsonb_array_elements_text(@projects::jsonb) listed(id)
        """;

    internal const string ById = $"""
        select {Columns}
          from public.agent_pool
         where org_id = @org_id and id = @id
        """;

    /// <summary>One row or none: none is either no such pool or another version than the one read.</summary>
    internal const string Update = $"""
        update public.agent_pool
           set concurrency_cap = coalesce(@concurrency_cap, concurrency_cap),
               capability = coalesce(@capability::jsonb, capability),
               state = coalesce(@state, state),
               execution_profile = case when @set_profile then @execution_profile::jsonb else execution_profile end
         where org_id = @org_id and id = @id and version = @version
        returning id
        """;

    internal const string FirstPage = $"""
        select {Columns}
          from public.agent_pool
         where org_id = @org_id
         order by created_at, id
         limit @limit
        """;

    internal const string NextPage = $"""
        select {Columns}
          from public.agent_pool
         where org_id = @org_id
           and (created_at, id) > (@cursor_created_at, @cursor_id)
         order by created_at, id
         limit @limit
        """;
}
