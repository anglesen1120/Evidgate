namespace Evidgate.Modules.Authoring.Trackers.Application;

internal enum TrackerProvider { JiraCloud, Linear }
internal enum TrackerConnectionState { Active, NeedsReauth, Disconnected }

/// <param name="ConsentId">The stored consent's id, set when a take returns it; <see cref="Guid.Empty"/> before.</param>
internal sealed record PendingConsent(
    Guid OrgId, Guid ProjectId, Guid UserId, TrackerProvider Provider,
    string RedirectUri, string? PkceVerifier, Guid ConsentId = default)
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
    DateTimeOffset? RefreshClaimUntil)
{
    /// <summary>The type name only: a printed record must never carry a token.</summary>
    public override string ToString() => nameof(TrackerTokenRow);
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
