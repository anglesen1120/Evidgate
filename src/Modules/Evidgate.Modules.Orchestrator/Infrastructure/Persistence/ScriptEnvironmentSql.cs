namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>The one read of <c>IScriptEnvironmentReader</c>: the current revision of a project environment by key.</summary>
internal static class ScriptEnvironmentSql
{
    /// <summary>
    /// The environment and its current revision in one statement. The pointer is joined to a revision of the same
    /// environment, and a deleted project answers nothing, so an unknown or foreign pair is indistinguishable.
    /// </summary>
    internal const string CurrentByKey = """
        select e.environment_key as key, r.revision_hash, r.base_urls::text as base_urls
          from public.environment e
          join public.environment_revision r
            on r.org_id = e.org_id
           and r.environment_id = e.id
           and r.id = e.current_revision_id
          join public.project p
            on p.org_id = e.org_id
           and p.id = e.project_id
           and p.status <> 'deleted'
         where e.org_id = @org_id
           and e.project_id = @project_id
           and e.environment_key = @environment_key
        """;
}
