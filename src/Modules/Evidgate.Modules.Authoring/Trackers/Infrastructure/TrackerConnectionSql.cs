namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The statements of the tracker connection store. Every one names <c>org_id</c>, so a sibling tenant's row is never
/// read even before row level security answers, and the status reads list only the non-credential columns.
/// </summary>
internal static class TrackerConnectionSql
{
    /// <summary>The columns of a connection as the API may show it: never a token column.</summary>
    private const string ViewColumns = "id, project_id, provider, state, granted_scopes, create_issue_enabled, created_at";

    /// <summary>Serialises one user's consent inserts so the cap below cannot be passed by concurrent starts.</summary>
    internal const string ConsentLock = "select pg_advisory_xact_lock(7413, hashtext(@lock_key))";

    /// <summary>
    /// Stores one pending consent unless the user already holds @max_open unspent, unexpired ones; the digest is the
    /// lookup key, the verifier is already ciphertext. Returns the id, or nothing when capped.
    /// </summary>
    internal const string InsertConsent = """
        insert into public.tracker_oauth_state
            (id, org_id, project_id, user_id, provider, state_hash, pkce_verifier_cipher, redirect_uri, expires_at, created_at,
             intent, connection_id)
        select @id::uuid, @org_id::uuid, @project_id::uuid, @user_id::uuid, @provider::text, @state_hash::bytea,
               @pkce_verifier_cipher::text, @redirect_uri::text, @expires_at::timestamptz, @now::timestamptz,
               @intent::text, @connection_id::uuid
         where (select count(*)
                  from public.tracker_oauth_state
                 where org_id = @org_id
                   and user_id = @user_id
                   and consumed_at is null
                   and expires_at > @now) < @max_open
        returning id
        """;

    /// <summary>
    /// Consumes a consent in one statement: the row is taken only when it belongs to the caller, is unspent and has
    /// not expired, so two concurrent callbacks cannot both succeed.
    /// </summary>
    internal const string TakeConsent = """
        update public.tracker_oauth_state
           set consumed_at = @now
         where org_id = @org_id
           and state_hash = @state_hash
           and user_id = @user_id
           and consumed_at is null
           and expires_at > @now
        returning id, project_id, provider, redirect_uri, pkce_verifier_cipher, connection_id
        """;

    /// <summary>The state a failed take found, to name the refusal; read only after the take returned no row.</summary>
    internal const string ConsentState = """
        select user_id, consumed_at is not null as consumed
          from public.tracker_oauth_state
         where org_id = @org_id
           and state_hash = @state_hash
        """;

    /// <summary>
    /// Completes the consent and stores its connection in one statement, so a consent cancelled by a disconnect
    /// yields no row. A conflict updates only a connection that needs reauthorisation, and replaces its refresh
    /// token (a reauth that grants none leaves none); an active connection is never overwritten.
    /// </summary>
    internal const string Upsert = $"""
        with claim as (
            update public.tracker_oauth_state
               set completed_at = @now
             where org_id = @org_id
               and id = @consent_id
               and user_id = @user_id
               and consumed_at is not null
               and completed_at is null
               and cancelled_at is null
            returning id)
        insert into public.tracker_connection as c
            (id, org_id, project_id, provider, created_by_membership_id, access_token_cipher, refresh_token_cipher,
             token_expires_at, granted_scopes)
        select @id::uuid, @org_id::uuid, @project_id::uuid, @provider::text, @membership_id::uuid,
               @access_token_cipher::text, @refresh_token_cipher::text, @token_expires_at::timestamptz,
               @granted_scopes::text
          from claim
        on conflict (org_id, project_id, provider) where state <> 'disconnected'
        do update set
            state = 'active',
            access_token_cipher = excluded.access_token_cipher,
            refresh_token_cipher = excluded.refresh_token_cipher,
            token_expires_at = excluded.token_expires_at,
            granted_scopes = excluded.granted_scopes,
            refresh_claim_id = null,
            refresh_claim_until = null
         where c.state = 'needs_reauth'
        returning {ViewColumns}
        """;

    /// <summary>The project's connections, live ones first then history newest first, so a live one is on the page whatever the history; no credential column.</summary>
    internal const string List = $"""
        select {ViewColumns}
          from public.tracker_connection
         where org_id = @org_id
           and project_id = @project_id
         order by (state = 'disconnected'), created_at desc, id desc
         limit 100
        """;

    /// <summary>The one non-disconnected connection of a project and provider; the partial unique key serves it.</summary>
    internal const string FindLive = $"""
        select {ViewColumns}
          from public.tracker_connection
         where org_id = @org_id
           and project_id = @project_id
           and provider = @provider
           and state <> 'disconnected'
        """;

    /// <summary>One non-disconnected connection of a project by id; no credential column, so the ownership check never touches a token.</summary>
    internal const string FindById = $"""
        select {ViewColumns}
          from public.tracker_connection
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state <> 'disconnected'
        """;

    /// <summary>The provider of a live connection, read unlocked so the consents can be cancelled before the connection row is locked.</summary>
    internal const string LiveProvider = """
        select provider
          from public.tracker_connection
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state <> 'disconnected'
        """;

    /// <summary>
    /// Binds a connection to the first upstream site an import read while the column is null, answering the bound site
    /// or nothing when it was already bound; the caller then reads <see cref="UpstreamResource"/> on a fresh snapshot.
    /// A set-once trigger keeps a later call from changing it.
    /// </summary>
    internal const string BindUpstreamResource = """
        update public.tracker_connection
           set upstream_resource_id = @resource_id
         where org_id = @org_id and project_id = @project_id and id = @id
           and upstream_resource_id is null
           and state <> 'disconnected'
        returning upstream_resource_id
        """;

    /// <summary>The site a live connection is bound to, or nothing; read after <see cref="BindUpstreamResource"/> answered nothing.</summary>
    internal const string UpstreamResource = """
        select upstream_resource_id
          from public.tracker_connection
         where org_id = @org_id and project_id = @project_id and id = @id
           and state <> 'disconnected'
        """;

    /// <summary>Disconnects a live connection and clears both ciphers and any refresh claim; returns its provider, or nothing.</summary>
    internal const string Disconnect = """
        update public.tracker_connection
           set state = 'disconnected',
               access_token_cipher = null,
               refresh_token_cipher = null,
               refresh_claim_id = null,
               refresh_claim_until = null,
               disconnected_at = @now
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state <> 'disconnected'
        returning provider
        """;

    /// <summary>
    /// The connection row the refresh path works on, locked against concurrent writers so the claim decision is serial;
    /// a disconnected row is gone to every caller.
    /// </summary>
    internal const string LockForRefresh = """
        select provider, state, access_token_cipher, refresh_token_cipher, token_expires_at,
               refresh_claim_id, refresh_claim_until, granted_scopes
          from public.tracker_connection
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state <> 'disconnected'
         for no key update
        """;

    /// <summary>Takes the refresh claim on an active row that holds no live claim; a lapsed claim may be taken over.</summary>
    internal const string ClaimRefresh = """
        update public.tracker_connection
           set refresh_claim_id = @claim_id,
               refresh_claim_until = @until
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'active'
           and (refresh_claim_id is null or refresh_claim_until <= @now)
        """;

    /// <summary>Stores a refreshed pair, expiry and scopes in one statement, only while the claim still owns the active row.</summary>
    internal const string StoreRefreshed = """
        update public.tracker_connection
           set access_token_cipher = @access_token_cipher,
               refresh_token_cipher = @refresh_token_cipher,
               token_expires_at = @token_expires_at,
               granted_scopes = @granted_scopes,
               refresh_claim_id = null,
               refresh_claim_until = null
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'active'
           and refresh_claim_id = @claim_id
        """;

    /// <summary>Records a revoked grant under our claim: the active row needs reauthorisation and keeps no credential or claim.</summary>
    internal const string MarkNeedsReauth = """
        update public.tracker_connection
           set state = 'needs_reauth',
               access_token_cipher = null,
               refresh_token_cipher = null,
               token_expires_at = null,
               refresh_claim_id = null,
               refresh_claim_until = null
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'active'
           and refresh_claim_id = @claim_id
        """;

    /// <summary>Records a grant with no refresh token as needing reauthorisation, when no live claim is held.</summary>
    internal const string MarkNeedsReauthWithoutClaim = """
        update public.tracker_connection
           set state = 'needs_reauth',
               access_token_cipher = null,
               refresh_token_cipher = null,
               token_expires_at = null,
               refresh_claim_id = null,
               refresh_claim_until = null
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'active'
           and (refresh_claim_id is null or refresh_claim_until <= @now)
        """;

    /// <summary>Clears the refresh claim when the caller still owns it; a lost claim is left to its owner.</summary>
    internal const string ClearRefreshClaim = """
        update public.tracker_connection
           set refresh_claim_id = null,
               refresh_claim_until = null
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and refresh_claim_id = @claim_id
        """;

    internal const string LockWriteConsent = """
        select id
          from public.tracker_oauth_state
         where org_id = @org_id
           and id = @id
           for no key update
        """;

    internal const string LockForWrite = """
        select provider, state, upstream_resource_id
          from public.tracker_connection
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state <> 'disconnected'
         for no key update
        """;

    // The consent is claimed first, the same lock order as a disconnect; only a still-active connection is upgraded.
    internal const string EnableWrite = """
        with claim as (
            update public.tracker_oauth_state
               set completed_at = @now
             where org_id = @org_id
               and id = @consent_id
               and user_id = @user_id
               and connection_id = @id
               and intent = 'write'
               and consumed_at is not null
               and completed_at is null
               and cancelled_at is null
            returning id)
        update public.tracker_connection as c
           set create_issue_enabled = true,
               access_token_cipher = @access_token_cipher,
               refresh_token_cipher = @refresh_token_cipher,
               token_expires_at = @token_expires_at,
               granted_scopes = @granted_scopes,
               refresh_claim_id = null,
               refresh_claim_until = null
          from claim
         where c.org_id = @org_id
           and c.project_id = @project_id
           and c.id = @id
           and c.state = 'active'
        returning c.id, c.project_id, c.provider, c.state, c.granted_scopes, c.create_issue_enabled, c.created_at
        """;

    // Every write-capable credential is erased, so nothing can write until the tracker is connected again.
    internal const string WithdrawWrite = """
        update public.tracker_connection
           set state = 'needs_reauth',
               create_issue_enabled = false,
               access_token_cipher = null,
               refresh_token_cipher = null,
               token_expires_at = null,
               refresh_claim_id = null,
               refresh_claim_until = null
         where org_id = @org_id
           and project_id = @project_id
           and id = @id
           and state = 'active'
           and (create_issue_enabled
                or case provider when 'jira_cloud' then 'write:jira-work' else 'issues:create' end
                   = any (string_to_array(granted_scopes, ' ')))
        returning provider
        """;

    internal const string CancelWriteConsents = """
        update public.tracker_oauth_state
           set consumed_at = coalesce(consumed_at, @now),
               cancelled_at = @now
         where org_id = @org_id
           and project_id = @project_id
           and connection_id = @id
           and completed_at is null
           and cancelled_at is null
           and (consumed_at is not null or expires_at > @now)
        """;

    /// <summary>
    /// Cancels every consent of the project and provider that has not completed: an unspent, unexpired one is spent
    /// and cancelled, and one already taken (an exchange in flight) is cancelled so its completion is refused.
    /// </summary>
    internal const string CancelOpenConsents = """
        update public.tracker_oauth_state
           set consumed_at = coalesce(consumed_at, @now),
               cancelled_at = @now
         where org_id = @org_id
           and project_id = @project_id
           and provider = @provider
           and completed_at is null
           and cancelled_at is null
           and (consumed_at is not null or expires_at > @now)
        """;
}
