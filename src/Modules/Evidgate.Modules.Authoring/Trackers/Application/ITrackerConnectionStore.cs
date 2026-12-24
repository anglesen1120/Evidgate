namespace Evidgate.Modules.Authoring.Trackers.Application;

internal enum TrackerProvider { JiraCloud, Linear }
internal enum TrackerConnectionState { Active, NeedsReauth, Disconnected }

/// <param name="ConsentId">The stored consent's id, set when a take returns it; <see cref="Guid.Empty"/> before.</param>
/// <param name="WriteConnectionId">The connection a write consent upgrades; null for an ordinary read consent.</param>
internal sealed record PendingConsent(
    Guid OrgId, Guid ProjectId, Guid UserId, TrackerProvider Provider,
    string RedirectUri, string? PkceVerifier, Guid ConsentId = default, Guid? WriteConnectionId = null)
{
    /// <summary>The type name only: a printed record must never carry the verifier.</summary>
    public override string ToString() => nameof(PendingConsent);
}

internal sealed record TrackerConnectionView(
    Guid Id, Guid ProjectId, TrackerProvider Provider, TrackerConnectionState State,
    IReadOnlyList<string> GrantedScopes, bool CreateIssueEnabled, DateTimeOffset CreatedAt);

/// <param name="MembershipId">The acting member, resolved by the caller; null when the user has no active membership.</param>
/// <param name="ConsentId">The consent this connection completes; an empty id completes nothing and is refused.</param>
internal sealed record NewTrackerConnection(
    Guid ProjectId, TrackerProvider Provider, Guid UserId, string AccessToken,
    string? RefreshToken, DateTimeOffset? ExpiresAt, IReadOnlyList<string> GrantedScopes,
    Guid? MembershipId = null, Guid ConsentId = default)
{
    /// <summary>The type name only: a printed record must never carry a token.</summary>
    public override string ToString() => nameof(NewTrackerConnection);
}

internal abstract record ConsentLookup
{
    internal sealed record Taken(PendingConsent Consent) : ConsentLookup;
    internal sealed record Unknown : ConsentLookup;
    internal sealed record Expired : ConsentLookup;
    internal sealed record Replayed : ConsentLookup;
    internal sealed record WrongUser : ConsentLookup;
}

internal interface ITrackerConnectionStore
{
    /// <summary>Stores the consent; false, with nothing stored, when the user already holds the cap of open consents.</summary>
    Task<bool> SaveConsentAsync(byte[] stateHash, PendingConsent consent, TimeSpan ttl, CancellationToken ct);
    Task<ConsentLookup> TakeConsentAsync(byte[] stateHash, Guid userId, CancellationToken ct);
    /// <summary>
    /// Stores the connection and completes its consent in one statement. Null, with no connection stored, when the
    /// consent was cancelled by a disconnect or completed, or when a live connection is not awaiting reauthorisation.
    /// </summary>
    Task<TrackerConnectionView?> CreateAsync(NewTrackerConnection connection, CancellationToken ct);
    Task<IReadOnlyList<TrackerConnectionView>> ListAsync(Guid projectId, CancellationToken ct);
    /// <summary>The project's non-disconnected connection for the provider, if any.</summary>
    Task<TrackerConnectionView?> FindLiveAsync(Guid projectId, TrackerProvider provider, CancellationToken ct);
    /// <summary>The project's non-disconnected connection with this id, or null: another project's, another tenant's and a disconnected id all read as absent.</summary>
    Task<TrackerConnectionView?> FindAsync(Guid projectId, Guid connectionId, CancellationToken ct);
    Task<bool> DisconnectAsync(Guid projectId, Guid connectionId, CancellationToken ct);
}

/// <summary>One non-disconnected connection as the refresh path reads it under a row lock; the tokens are unprotected.</summary>
/// <param name="RefreshClaimId">The caller that holds the refresh claim, or null.</param>
/// <param name="RefreshClaimUntil">When the claim lapses; another caller may take a lapsed claim over.</param>
internal sealed record TrackerTokenRow(
    TrackerProvider Provider,
    TrackerConnectionState State,
    string? AccessToken,
    string? RefreshToken,
    DateTimeOffset? ExpiresAt,
    Guid? RefreshClaimId,
    DateTimeOffset? RefreshClaimUntil,
    bool CanWrite = false)
{
    /// <summary>The type name only: a printed record must never carry a token.</summary>
    public override string ToString() => nameof(TrackerTokenRow);
}

/// <summary>A connection as a write consent or a withdrawal locks it.</summary>
/// <param name="Provider">The tracker.</param>
/// <param name="State">The connection state.</param>
/// <param name="UpstreamResourceId">The provider's own tenant handle once a sync bound it.</param>
internal sealed record TrackerWriteTarget(TrackerProvider Provider, TrackerConnectionState State, string? UpstreamResourceId);

/// <summary>The write grant of one connection: the only statements that turn issue creation on or off.</summary>
internal interface ITrackerWriteStore
{
    /// <summary>Locks one consent row; take it before the connection.</summary>
    Task LockWriteConsentAsync(Guid consentId, CancellationToken ct);

    /// <summary>Locks the non-disconnected connection row, or answers null.</summary>
    Task<TrackerWriteTarget?> LockForWriteAsync(Guid projectId, Guid connectionId, CancellationToken ct);

    /// <summary>Stores the write grant on a still-active connection and completes its consent; null when either is gone.</summary>
    Task<TrackerConnectionView?> EnableWriteAsync(PendingConsent consent, TrackerToken token, CancellationToken ct);

    /// <summary>
    /// Cancels open write consents, then turns writing off and erases a write-capable credential. False when the
    /// connection held no write grant.
    /// </summary>
    Task<bool> WithdrawWriteAsync(Guid projectId, Guid connectionId, CancellationToken ct);
}

/// <summary>
/// The statements the token source runs in its own short tenant units: the row lock, the refresh claim and the one
/// conditional write that replaces both tokens or records a revoked grant.
/// </summary>
internal interface ITrackerTokenStore
{
    /// <summary>Locks the non-disconnected connection row (<c>for no key update</c>) and returns it; null when gone or disconnected.</summary>
    Task<TrackerTokenRow?> LockForRefreshAsync(Guid projectId, Guid connectionId, CancellationToken ct);

    /// <summary>Takes the claim when the row is active and holds no live claim; false otherwise.</summary>
    Task<bool> TryClaimRefreshAsync(
        Guid projectId, Guid connectionId, Guid claimId, DateTimeOffset now, DateTimeOffset until, CancellationToken ct);

    /// <summary>
    /// Replaces both ciphers, the expiry and the scopes in one statement and clears the claim, only while the row is
    /// active and <paramref name="claimId"/> still owns it; false when nothing was written.
    /// </summary>
    Task<bool> StoreRefreshedAsync(
        Guid projectId, Guid connectionId, TrackerProvider provider, Guid claimId,
        string accessToken, string refreshToken, DateTimeOffset? expiresAt, IReadOnlyList<string> grantedScopes,
        CancellationToken ct);

    /// <summary>
    /// Marks the active row <c>needs_reauth</c>, clears both ciphers and the claim; with a null <paramref name="claimId"/>
    /// any active row is taken, else only one the claim still owns. False when nothing was written.
    /// </summary>
    Task<bool> MarkNeedsReauthAsync(Guid projectId, Guid connectionId, Guid? claimId, CancellationToken ct);

    /// <summary>Clears the claim when <paramref name="claimId"/> still holds it.</summary>
    Task ClearRefreshClaimAsync(Guid projectId, Guid connectionId, Guid claimId, CancellationToken ct);
}
