using Evidgate.Modules.Orchestrator.Domain;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>One live origin of a project, as a job document is built from it and checked against it.</summary>
internal sealed class LiveOriginRow
{
    public Guid Id { get; set; }

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; }

    public string Render() => new HostedOrigin(Host, Port).Render();
}

/// <summary>The SQL of a project's hosted origins. Every statement runs in the caller's tenant transaction.</summary>
internal static class HostedOriginSql
{
    /// <summary>The project's live origins, oldest first; the limit keeps them few.</summary>
    internal const string ListLive = """
        select id, host, port, created_at
          from public.hosted_egress_origin
         where org_id = @org_id and project_id = @project_id and removed_at is null
         order by created_at, id
        """;

    /// <summary>Serialises the cap check and every insert of one project; taken before the count, in its own statement.</summary>
    internal const string LockProject = "select pg_advisory_xact_lock(7423, hashtext(@project_id::text))";

    /// <summary>Live origins of the project, counted after <see cref="LockProject"/> is held.</summary>
    internal const string CountLive = """
        select count(*)
          from public.hosted_egress_origin
         where org_id = @org_id and project_id = @project_id and removed_at is null
        """;

    /// <summary>Whether the project exists in this organization and is not deleted; a foreign or unknown project is absent.</summary>
    internal const string ProjectExists = """
        select p.id
          from public.project p
         where p.org_id = @org_id and p.id = @project_id and p.status <> 'deleted'
        """;

    /// <summary>The live row of that site, when there is one; the live-key index makes the insert a no-op instead.</summary>
    internal const string FindLive = """
        select id
          from public.hosted_egress_origin
         where org_id = @org_id and project_id = @project_id and host = @host and port = @port and removed_at is null
        """;

    /// <summary>Inserts one live origin; no row when the same live site or a race takes it.</summary>
    internal const string Insert = """
        insert into public.hosted_egress_origin (id, org_id, project_id, host, port)
        values (@id, @org_id, @project_id, @host, @port)
        on conflict (org_id, project_id, host, port) where removed_at is null do nothing
        returning id, created_at
        """;

    /// <summary>Removes one live origin of the project; only a live row changes.</summary>
    internal const string Remove = """
        update public.hosted_egress_origin
           set removed_at = now()
         where org_id = @org_id and project_id = @project_id and id = @id and removed_at is null
        """;
}
