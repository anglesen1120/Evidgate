using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The stored states of an AI consent; <c>0142</c> holds the same set and the legal transitions.</summary>
internal static class HealingOptInStates
{
    internal const string Requested = "requested";
    internal const string Active = "active";
    internal const string Rejected = "rejected";
    internal const string Expired = "expired";
    internal const string Revoked = "revoked";

    /// <summary>How long a request waits for its second admin before it can never become active.</summary>
    internal static readonly TimeSpan RequestWindow = TimeSpan.FromDays(30);
}

/// <summary>How an active consent was given; <c>0214</c> holds the same set and binds each mode to its persons.</summary>
internal static class HealingOptInModes
{
    /// <summary>A second member approved a request another member made.</summary>
    internal const string TwoPerson = "two_person";

    /// <summary>The only active member of the workspace requested and approved alone.</summary>
    internal const string SoleMember = "sole_member";
}

/// <summary>One <c>healing_optin</c> row; <see cref="Scope"/> is the stored JSON text.</summary>
internal sealed record HealingOptInRow(
    Guid Id,
    string Provider,
    string State,
    string Scope,
    Guid RequestedBy,
    DateTimeOffset RequestedAt,
    DateTimeOffset RequestedExpiresAt,
    Guid? ApprovedBy,
    DateTimeOffset? ApprovedAt,
    bool TestDataOnlyAcknowledged,
    Guid? ClosedBy,
    DateTimeOffset? ClosedAt,
    string? CloseReason,
    Guid? RevokedBy,
    DateTimeOffset? RevokedAt,
    string? RevokeReason,
    string Mode);

/// <summary>
/// The only data path to <c>healing_optin</c>, inside the caller's tenant transaction: RLS keeps another org's rows
/// invisible, and every statement also names the org.
/// </summary>
internal sealed class HealingOptInStore(ITenantDb db, ITenantScopeAccessor scopes)
{
    private const string Columns = """
        id, provider, state, scope::text as scope, requested_by, requested_at, requested_expires_at, approved_by,
        approved_at, test_data_only_acknowledged, closed_by, closed_at, close_reason, revoked_by, revoked_at, revoke_reason,
        mode
        """;

    // A new request closes the ones past their window before it claims the provider; GET never writes, and a refused
    // approve or reject rolls back, so neither persists an expiry.
    private const string ExpireStaleSql = """
        update public.healing_optin
           set state = 'expired', closed_at = now(), close_reason = 'request window passed'
         where org_id = @org_id::uuid and state = 'requested' and requested_expires_at <= now()
        """;

    // ON CONFLICT on the live-record index: of two concurrent requests one inserts and the other gets no row.
    private const string InsertSql = $"""
        insert into public.healing_optin (id, org_id, provider, scope, requested_by, requested_expires_at)
        values (@id, @org_id::uuid, @provider::text, @scope::jsonb, @requested_by::uuid,
                now() + make_interval(secs => @window_seconds::double precision))
        on conflict (org_id, provider) where state in ('requested', 'active') do nothing
        returning {Columns}
        """;

    // The person rule follows the mode: two people for two_person, the same person for sole_member. The database
    // check (0214) refuses any other pairing, so a wrong mode cannot be stored.
    private const string ApproveSql = $"""
        update public.healing_optin
           set state = 'active', approved_by = @actor::uuid, approved_at = now(), test_data_only_acknowledged = true,
               mode = @mode::text
         where org_id = @org_id::uuid and id = @id::uuid and state = 'requested' and requested_expires_at > now()
           and (requested_by = @actor::uuid) = (@mode::text = 'sole_member')
        returning {Columns}
        """;

    private const string RejectSql = $"""
        update public.healing_optin
           set state = 'rejected', closed_by = @actor::uuid, closed_at = now(), close_reason = @reason::text
         where org_id = @org_id::uuid and id = @id::uuid and state = 'requested' and requested_expires_at > now()
        returning {Columns}
        """;

    private const string RevokeSql = $"""
        update public.healing_optin
           set state = 'revoked', revoked_by = @actor::uuid, revoked_at = now(), revoke_reason = @reason::text
         where org_id = @org_id::uuid and id = @id::uuid and state = 'active'
        returning {Columns}
        """;

    private const string FindSql = $"""
        select {Columns} from public.healing_optin where org_id = @org_id::uuid and id = @id::uuid
        """;

    // Read live for every send: nothing caches a consent, so a committed revoke stops the next one.
    private const string FindActiveSql = """
        select id
          from public.healing_optin
         where org_id = @org_id::uuid
           and provider = @provider::text
           and state = 'active'
           and (scope @> '{"all": true}'::jsonb or scope -> 'projects' @> to_jsonb(@project_id::text))
        """;

    private const string FindPendingSql = """
        select id
          from public.healing_optin
         where org_id = @org_id::uuid
           and provider = @provider::text
           and state = 'requested'
           and requested_expires_at > now()
           and (scope @> '{"all": true}'::jsonb or scope -> 'projects' @> to_jsonb(@project_id::text))
        """;

    private const string ListSql = $"""
        select {Columns}
          from public.healing_optin
         where org_id = @org_id::uuid
           and (@before_at::timestamptz is null or (requested_at, id) < (@before_at::timestamptz, @before_id::uuid))
         order by requested_at desc, id desc
         limit @limit
        """;

    private const string CountLiveProjectsSql = """
        select count(*)::int from public.project
         where org_id = @org_id::uuid and id = any(@ids) and status <> 'deleted'
        """;

    private Guid OrgId => scopes.Require().OrgId;

    internal Task ExpireStaleAsync(CancellationToken cancellationToken) =>
        db.ExecuteAsync(ExpireStaleSql, new { org_id = OrgId }, cancellationToken);

    /// <summary>The new request, or null when a requested or active record already holds the provider.</summary>
    internal Task<HealingOptInRow?> InsertRequestAsync(
        string provider,
        string scope,
        Guid requestedBy,
        CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<HealingOptInRow>(
            InsertSql,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = OrgId,
                provider,
                scope,
                requested_by = requestedBy,
                window_seconds = HealingOptInStates.RequestWindow.TotalSeconds,
            },
            cancellationToken);

    /// <summary>
    /// The approved row, or null when it is not an unexpired request whose requester matches the mode: another
    /// member for <see cref="HealingOptInModes.TwoPerson"/>, the actor for <see cref="HealingOptInModes.SoleMember"/>.
    /// </summary>
    internal Task<HealingOptInRow?> ApproveAsync(Guid id, Guid actor, string mode, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<HealingOptInRow>(
            ApproveSql, new { org_id = OrgId, id, actor, mode }, cancellationToken);

    internal Task<HealingOptInRow?> RejectAsync(Guid id, Guid actor, string reason, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<HealingOptInRow>(
            RejectSql, new { org_id = OrgId, id, actor, reason }, cancellationToken);

    internal Task<HealingOptInRow?> RevokeAsync(Guid id, Guid actor, string reason, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<HealingOptInRow>(
            RevokeSql, new { org_id = OrgId, id, actor, reason }, cancellationToken);

    internal Task<HealingOptInRow?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<HealingOptInRow>(FindSql, new { org_id = OrgId, id }, cancellationToken);

    /// <summary>The active consent for this destination that covers the project, or null.</summary>
    internal Task<Guid?> FindActiveAsync(string provider, Guid projectId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<Guid?>(
            FindActiveSql,
            new { org_id = OrgId, provider, project_id = projectId.ToString("D") },
            cancellationToken);

    /// <summary>The unexpired request for this destination that covers the project, or null.</summary>
    internal Task<Guid?> FindPendingAsync(string provider, Guid projectId, CancellationToken cancellationToken) =>
        db.QuerySingleOrDefaultAsync<Guid?>(
            FindPendingSql,
            new { org_id = OrgId, provider, project_id = projectId.ToString("D") },
            cancellationToken);

    /// <summary>Newest request first, starting after <paramref name="before"/> when given.</summary>
    internal Task<IReadOnlyList<HealingOptInRow>> ListAsync(
        (DateTimeOffset At, Guid Id)? before,
        int limit,
        CancellationToken cancellationToken) =>
        db.QueryAsync<HealingOptInRow>(
            ListSql,
            new { org_id = OrgId, before_at = before?.At, before_id = before?.Id, limit },
            cancellationToken);

    /// <summary>How many of the ids are live projects of this org; the write check of a project scope.</summary>
    internal Task<int> CountLiveProjectsAsync(Guid[] ids, CancellationToken cancellationToken) =>
        db.ScalarAsync<int>(CountLiveProjectsSql, new { org_id = OrgId, ids }, cancellationToken);
}
