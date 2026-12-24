namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The statements of the agent pool routes, each scoped by <c>org_id</c> on top of row level security.</summary>
internal static class AgentPoolSql
{
    private const string Columns =
        "id, pool_key, concurrency_cap, capability::text as capability, state, version, created_at, updated_at";

    /// <summary>
    /// Held to the end of the transaction, so creates of one organization count and insert one after another.
    /// </summary>
    internal const string LockCreates = "select pg_advisory_xact_lock(7421, hashtext(@org_id::text))";

    internal const string Count = "select count(*) from public.agent_pool where org_id = @org_id";

    internal const string Insert = $"""
        insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
        values (@id, @org_id, @pool_key, @concurrency_cap, @capability::jsonb)
        on conflict (org_id, pool_key) do nothing
        returning {Columns}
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
               state = coalesce(@state, state)
         where org_id = @org_id and id = @id and version = @version
        returning {Columns}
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
