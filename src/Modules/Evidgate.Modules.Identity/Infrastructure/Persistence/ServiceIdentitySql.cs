namespace Evidgate.Modules.Identity.Infrastructure.Persistence;

/// <summary>The statements of the service-identity routes and of the agent token exchange.</summary>
internal static class ServiceIdentitySql
{
    /// <summary>Serialises creates of one organization, so the cap is not passed by two that count together.</summary>
    internal const string LockCreates = "select pg_advisory_xact_lock(7422, hashtext(@org_id::text))";

    internal const string CountActive = """
        select count(*)
          from public.service_identity
         where org_id = @org_id
           and revoked_at is null
           and expires_at > @now
        """;

    internal const string PoolKey = "select pool_key from public.agent_pool where org_id = @org_id and id = @pool_id";

    internal const string Insert = """
        insert into public.service_identity (id, org_id, pool_id, name, public_key, expires_at, created_by, created_at)
        values (@id, @org_id, @pool_id, @name, @public_key, @expires_at, @created_by, @created_at)
        """;

    /// <summary>No key column: the list never reads key material.</summary>
    internal const string List = """
        select id as Id, name as Name, pool_id as PoolId, expires_at as ExpiresAt, revoked_at as RevokedAt,
               last_seen_at as LastSeenAt, created_by as CreatedBy, created_at as CreatedAt
          from public.service_identity
         where org_id = @org_id
           and (@cursor_created_at::timestamptz is null or (created_at, id) > (@cursor_created_at, @cursor_id::uuid))
         order by created_at, id
         limit @limit
        """;

    /// <summary>Clamped to <c>created_at</c>, so a clock that stepped back never breaks the check constraint.</summary>
    internal const string Revoke = """
        update public.service_identity
           set revoked_at = greatest(@now, created_at)
         where id = @id
           and revoked_at is null
        """;

    internal const string Exists = "select exists (select 1 from public.service_identity where id = @id)";

    /// <summary>What an exchange and every agent request read: the status is never taken from a token.</summary>
    internal const string Read = """
        select s.pool_id as PoolId, s.public_key as PublicKey, s.expires_at as ExpiresAt,
               s.revoked_at as RevokedAt, o.status = 'active' as OrgActive
          from public.service_identity s
          join public.organization o on o.id = s.org_id
         where s.org_id = @org_id
           and s.id = @id
        """;

    /// <summary>Zero rows means the assertion id was used before; a concurrent use waits and then inserts nothing.</summary>
    internal const string InsertIssue = """
        insert into public.agent_token_issue (org_id, service_identity_id, assertion_id, expires_at)
        values (@org_id, @id, @assertion_id, @expires_at)
        on conflict do nothing
        """;

    /// <summary>At most one write a minute for each identity.</summary>
    internal const string Touch = """
        update public.service_identity
           set last_seen_at = @now
         where org_id = @org_id
           and id = @id
           and (last_seen_at is null or last_seen_at <= @now::timestamptz - interval '60 seconds')
        """;
}
