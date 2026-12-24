using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Trackers.Application;

namespace Evidgate.Modules.Authoring.Trackers.Infrastructure;

/// <summary>
/// The tracker connection store over the caller's open tenant scope. Tokens are protected before they are bound and
/// unprotected only for the PKCE verifier a consent hands back; the status reads never select a credential column.
/// The organisation always comes from the scope, never from an argument, and every statement names it.
/// </summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="scopes">The open tenant scope.</param>
/// <param name="protector">Protects tokens and the PKCE verifier at rest.</param>
/// <param name="time">The clock for expiry and disconnect stamps.</param>
internal sealed class TrackerConnectionStore(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    TrackerTokenProtector protector,
    TimeProvider time) : ITrackerConnectionStore, ITrackerTokenStore, ITrackerWriteStore
{
    /// <summary>Unspent, unexpired consents one user may hold; a start past it is refused, as GitHub's install flow does.</summary>
    internal const int MaxOpenConsentsPerUser = 10;

    /// <inheritdoc />
    public async Task<bool> SaveConsentAsync(byte[] stateHash, PendingConsent consent, TimeSpan ttl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stateHash);
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);

        var orgId = scopes.Require().OrgId;
        if (consent.OrgId != orgId)
        {
            throw new InvalidOperationException("the consent names a different tenant than the open scope");
        }

        var now = time.GetUtcNow();
        await db.ExecuteAsync(
            TrackerConnectionSql.ConsentLock,
            new { lock_key = $"{orgId:D}:{consent.UserId:D}" },
            ct).ConfigureAwait(false);
        var stored = await db.ScalarAsync<Guid?>(
            TrackerConnectionSql.InsertConsent,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = consent.ProjectId,
                user_id = consent.UserId,
                provider = TrackerWire.Code(consent.Provider),
                state_hash = stateHash,
                pkce_verifier_cipher = consent.PkceVerifier is null ? null : protector.ProtectPkceVerifier(consent.PkceVerifier),
                redirect_uri = consent.RedirectUri,
                expires_at = now + ttl,
                now,
                max_open = MaxOpenConsentsPerUser,
                intent = consent.WriteConnectionId is null ? "read" : "write",
                connection_id = consent.WriteConnectionId,
            },
            ct).ConfigureAwait(false);
        return stored is not null;
    }

    /// <inheritdoc />
    public async Task<ConsentLookup> TakeConsentAsync(byte[] stateHash, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stateHash);

        var orgId = scopes.Require().OrgId;
        var taken = await db.QuerySingleOrDefaultAsync<TrackerConsentRow>(
            TrackerConnectionSql.TakeConsent,
            new { org_id = orgId, state_hash = stateHash, user_id = userId, now = time.GetUtcNow() },
            ct).ConfigureAwait(false);
        if (taken is not null)
        {
            var verifier = taken.PkceVerifierCipher is null ? null : protector.UnprotectPkceVerifier(taken.PkceVerifierCipher);
            return new ConsentLookup.Taken(new PendingConsent(
                orgId, taken.ProjectId, userId, TrackerWire.ParseProvider(taken.Provider), taken.RedirectUri, verifier,
                taken.Id, taken.ConnectionId));
        }

        // Nothing was consumed. The follow-up read only names the refusal; another tenant's digest is invisible under
        // row level security and reads as unknown, and a digest of another user is reported before spent or expired.
        var seen = await db.QuerySingleOrDefaultAsync<TrackerConsentStateRow>(
            TrackerConnectionSql.ConsentState,
            new { org_id = orgId, state_hash = stateHash },
            ct).ConfigureAwait(false);
        if (seen is null)
        {
            return new ConsentLookup.Unknown();
        }

        if (seen.UserId != userId)
        {
            return new ConsentLookup.WrongUser();
        }

        return seen.Consumed ? new ConsentLookup.Replayed() : new ConsentLookup.Expired();
    }

    /// <inheritdoc />
    public async Task<TrackerConnectionView?> CreateAsync(NewTrackerConnection connection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var orgId = scopes.Require().OrgId;
        var row = await db.QuerySingleOrDefaultAsync<TrackerConnectionRow>(
            TrackerConnectionSql.Upsert,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                project_id = connection.ProjectId,
                provider = TrackerWire.Code(connection.Provider),
                user_id = connection.UserId,
                consent_id = connection.ConsentId,
                membership_id = connection.MembershipId,
                now = time.GetUtcNow(),
                access_token_cipher = protector.ProtectToken(connection.Provider, connection.AccessToken),
                refresh_token_cipher = connection.RefreshToken is null
                    ? null
                    : protector.ProtectToken(connection.Provider, connection.RefreshToken),
                token_expires_at = connection.ExpiresAt,
                granted_scopes = TrackerWire.JoinScopes(connection.GrantedScopes),
            },
            ct).ConfigureAwait(false);

        return row is null ? null : TrackerWire.ToView(row);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TrackerConnectionView>> ListAsync(Guid projectId, CancellationToken ct)
    {
        var rows = await db.QueryAsync<TrackerConnectionRow>(
            TrackerConnectionSql.List,
            new { org_id = scopes.Require().OrgId, project_id = projectId },
            ct).ConfigureAwait(false);

        return [.. rows.Select(TrackerWire.ToView)];
    }

    /// <inheritdoc />
    public async Task<TrackerConnectionView?> FindLiveAsync(Guid projectId, TrackerProvider provider, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerConnectionRow>(
            TrackerConnectionSql.FindLive,
            new { org_id = scopes.Require().OrgId, project_id = projectId, provider = TrackerWire.Code(provider) },
            ct).ConfigureAwait(false);
        return row is null ? null : TrackerWire.ToView(row);
    }

    /// <inheritdoc />
    public async Task<TrackerConnectionView?> FindAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerConnectionRow>(
            TrackerConnectionSql.FindById,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = connectionId },
            ct).ConfigureAwait(false);
        return row is null ? null : TrackerWire.ToView(row);
    }

    // A tampered or foreign cipher reads as "no usable token": the caller asks for reauthorisation and nothing is echoed.
    private string? Unprotect(TrackerProvider provider, TrackerConnectionState state, string? cipher)
    {
        if (state != TrackerConnectionState.Active || string.IsNullOrEmpty(cipher))
        {
            return null;
        }

        try
        {
            return protector.UnprotectToken(provider, cipher);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> DisconnectAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var orgId = scopes.Require().OrgId;
        var now = time.GetUtcNow();
        var live = await db.ScalarAsync<string>(
            TrackerConnectionSql.LiveProvider,
            new { org_id = orgId, project_id = projectId, id = connectionId },
            ct).ConfigureAwait(false);
        if (live is null)
        {
            return false;
        }

        // Consents go first: a completion locks its consent before the connection, so this order cannot deadlock with
        // it, and an exchange still in flight finds its consent cancelled and stores nothing.
        await db.ExecuteAsync(
            TrackerConnectionSql.CancelOpenConsents,
            new { org_id = orgId, project_id = projectId, provider = live, now },
            ct).ConfigureAwait(false);
        var disconnected = await db.ScalarAsync<string>(
            TrackerConnectionSql.Disconnect,
            new { org_id = orgId, project_id = projectId, id = connectionId, now },
            ct).ConfigureAwait(false);
        return disconnected is not null;
    }

    /// <inheritdoc />
    public async Task LockWriteConsentAsync(Guid consentId, CancellationToken ct) =>
        await db.ScalarAsync<Guid?>(
            TrackerConnectionSql.LockWriteConsent,
            new { org_id = scopes.Require().OrgId, id = consentId },
            ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<TrackerWriteTarget?> LockForWriteAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerWriteTargetRow>(
            TrackerConnectionSql.LockForWrite,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = connectionId },
            ct).ConfigureAwait(false);
        return row is null
            ? null
            : new TrackerWriteTarget(
                TrackerWire.ParseProvider(row.Provider), TrackerWire.ParseState(row.State), row.UpstreamResourceId);
    }

    public async Task<TrackerConnectionView?> EnableWriteAsync(
        PendingConsent consent, TrackerToken token, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(consent);
        ArgumentNullException.ThrowIfNull(token);

        var connectionId = consent.WriteConnectionId
            ?? throw new ArgumentException("the consent is not a write consent", nameof(consent));
        var row = await db.QuerySingleOrDefaultAsync<TrackerConnectionRow>(
            TrackerConnectionSql.EnableWrite,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = consent.ProjectId,
                id = connectionId,
                consent_id = consent.ConsentId,
                user_id = consent.UserId,
                now = time.GetUtcNow(),
                access_token_cipher = protector.ProtectToken(consent.Provider, token.AccessToken),
                refresh_token_cipher = token.RefreshToken is null
                    ? null
                    : protector.ProtectToken(consent.Provider, token.RefreshToken),
                token_expires_at = token.ExpiresAt,
                granted_scopes = TrackerWire.JoinScopes(token.GrantedScopes),
            },
            ct).ConfigureAwait(false);
        return row is null ? null : TrackerWire.ToView(row);
    }

    public async Task<bool> WithdrawWriteAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var parameters = new
        {
            org_id = scopes.Require().OrgId,
            project_id = projectId,
            id = connectionId,
            now = time.GetUtcNow(),
        };

        // Consents first (the disconnect's lock order), so an upgrade still in flight cannot switch writing back on.
        await db.ExecuteAsync(TrackerConnectionSql.CancelWriteConsents, parameters, ct).ConfigureAwait(false);
        return await db.ScalarAsync<string>(TrackerConnectionSql.WithdrawWrite, parameters, ct).ConfigureAwait(false) is not null;
    }

    public async Task<TrackerTokenRow?> LockForRefreshAsync(Guid projectId, Guid connectionId, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<TrackerTokenRowDto>(
            TrackerConnectionSql.LockForRefresh,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = connectionId },
            ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var provider = TrackerWire.ParseProvider(row.Provider);
        var state = TrackerWire.ParseState(row.State);
        return new TrackerTokenRow(
            provider,
            state,
            Unprotect(provider, state, row.AccessTokenCipher),
            Unprotect(provider, state, row.RefreshTokenCipher),
            row.TokenExpiresAt,
            row.RefreshClaimId,
            row.RefreshClaimUntil,
            TrackerProviders.CanWrite(provider, row.GrantedScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
    }

    /// <inheritdoc />
    public async Task<bool> TryClaimRefreshAsync(
        Guid projectId, Guid connectionId, Guid claimId, DateTimeOffset now, DateTimeOffset until, CancellationToken ct)
    {
        var updated = await db.ExecuteAsync(
            TrackerConnectionSql.ClaimRefresh,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = connectionId, claim_id = claimId, now, until },
            ct).ConfigureAwait(false);
        return updated == 1;
    }

    /// <inheritdoc />
    public async Task<bool> StoreRefreshedAsync(
        Guid projectId, Guid connectionId, TrackerProvider provider, Guid claimId,
        string accessToken, string refreshToken, DateTimeOffset? expiresAt, IReadOnlyList<string> grantedScopes,
        CancellationToken ct)
    {
        var updated = await db.ExecuteAsync(
            TrackerConnectionSql.StoreRefreshed,
            new
            {
                org_id = scopes.Require().OrgId,
                project_id = projectId,
                id = connectionId,
                claim_id = claimId,
                access_token_cipher = protector.ProtectToken(provider, accessToken),
                refresh_token_cipher = protector.ProtectToken(provider, refreshToken),
                token_expires_at = expiresAt,
                granted_scopes = TrackerWire.JoinScopes(grantedScopes),
            },
            ct).ConfigureAwait(false);
        return updated == 1;
    }

    /// <inheritdoc />
    public async Task<bool> MarkNeedsReauthAsync(Guid projectId, Guid connectionId, Guid? claimId, CancellationToken ct)
    {
        var orgId = scopes.Require().OrgId;
        var updated = claimId is { } claim
            ? await db.ExecuteAsync(
                TrackerConnectionSql.MarkNeedsReauth,
                new { org_id = orgId, project_id = projectId, id = connectionId, claim_id = claim },
                ct).ConfigureAwait(false)
            : await db.ExecuteAsync(
                TrackerConnectionSql.MarkNeedsReauthWithoutClaim,
                new { org_id = orgId, project_id = projectId, id = connectionId, now = time.GetUtcNow() },
                ct).ConfigureAwait(false);
        return updated == 1;
    }

    /// <inheritdoc />
    public async Task ClearRefreshClaimAsync(Guid projectId, Guid connectionId, Guid claimId, CancellationToken ct)
    {
        await db.ExecuteAsync(
            TrackerConnectionSql.ClearRefreshClaim,
            new { org_id = scopes.Require().OrgId, project_id = projectId, id = connectionId, claim_id = claimId },
            ct).ConfigureAwait(false);
    }
}
