using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The access token of one connection: a live, unexpired stored token is returned as is; an expired or rejected one
/// is refreshed once across concurrent callers through a short database claim, with the provider call outside any
/// transaction. A revoked grant leaves the connection needing reauthorisation and stops all further provider calls.
/// </summary>
internal sealed class TrackerTokenSource(
    ITrackerTokenStore store,
    ITrackerProviderClient providers,
    ITenantScopeFactory scopes,
    ITenantDb db,
    IAuditTrail audit,
    TimeProvider time) : ITrackerTokenSource
{
    /// <summary>A token expiring within this window is treated as expired, so a call in flight is not refused for clock skew.</summary>
    internal static readonly TimeSpan ExpirySkew = TimeSpan.FromSeconds(60);

    /// <summary>How long a refresh claim lives; a cancelled caller tries to clear it sooner.</summary>
    internal static readonly TimeSpan ClaimLength = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    // 48 polls of 250 ms: waiters give up at about 12 s, past the provider's 10 s deadline.
    private const int MaxPolls = 48;

    private static readonly AuditActor SystemActor = new(AuditActorTypes.System, "system");

    /// <inheritdoc />
    public async Task<TrackerTokenResult> GetAsync(
        Guid orgId, Guid projectId, Guid connectionId, string? rejectedToken, CancellationToken cancellationToken)
    {
        for (var polls = 0; ; polls++)
        {
            var step = await ReadOrClaimAsync(orgId, projectId, connectionId, rejectedToken, cancellationToken)
                .ConfigureAwait(false);
            switch (step)
            {
                case UnitA.Done done:
                    return done.Result;
                case UnitA.Claimed claimed:
                    return await RefreshAsync(orgId, projectId, connectionId, claimed.ClaimId, claimed.Row, cancellationToken)
                        .ConfigureAwait(false);
                default:
                    if (polls >= MaxPolls)
                    {
                        return new TrackerTokenResult.Unavailable();
                    }

                    // Another caller holds a live claim: wait without holding a lock or an open tenant scope.
                    await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>
    /// Unit A: locks the row, then answers with a usable token, marks a refreshable grant for reauthorisation, or takes
    /// the refresh claim and commits it so the provider call runs outside any transaction.
    /// </summary>
    private async Task<UnitA> ReadOrClaimAsync(
        Guid orgId, Guid projectId, Guid connectionId, string? rejectedToken, CancellationToken ct)
    {
        await using var scope = await scopes.BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken: ct)
            .ConfigureAwait(false);
        var row = await store.LockForRefreshAsync(projectId, connectionId, ct).ConfigureAwait(false);
        if (row is null)
        {
            return new UnitA.Done(new TrackerTokenResult.Gone());
        }

        if (row.State == TrackerConnectionState.NeedsReauth)
        {
            return new UnitA.Done(new TrackerTokenResult.NeedsReauth());
        }

        var now = time.GetUtcNow();
        if (IsUsable(row, rejectedToken, now))
        {
            await scope.CommitAsync(ct).ConfigureAwait(false);
            return new UnitA.Done(new TrackerTokenResult.Usable(row.Provider, row.AccessToken!));
        }

        if (row.RefreshClaimUntil is { } until && until > now)
        {
            await scope.CommitAsync(ct).ConfigureAwait(false);
            return new UnitA.Busy();
        }

        if (row.RefreshToken is null)
        {
            await RecordNeedsReauthAsync(orgId, projectId, connectionId, row.Provider, claimId: null, ct)
                .ConfigureAwait(false);
            await scope.CommitAsync(ct).ConfigureAwait(false);
            return new UnitA.Done(new TrackerTokenResult.NeedsReauth());
        }

        var claimId = Guid.CreateVersion7();
        if (!await store.TryClaimRefreshAsync(projectId, connectionId, claimId, now, now + ClaimLength, ct).ConfigureAwait(false))
        {
            await scope.CommitAsync(ct).ConfigureAwait(false);
            return new UnitA.Busy();
        }

        await scope.CommitAsync(ct).ConfigureAwait(false);
        return new UnitA.Claimed(claimId, row);
    }

    private static bool IsUsable(TrackerTokenRow row, string? rejectedToken, DateTimeOffset now) =>
        row.State == TrackerConnectionState.Active
        && row.AccessToken is not null
        && !string.Equals(row.AccessToken, rejectedToken, StringComparison.Ordinal)
        && (row.ExpiresAt is null || row.ExpiresAt > now + ExpirySkew);

    /// <summary>The provider call runs here, outside any transaction; a cancelled caller drops its claim so no one waits long.</summary>
    private async Task<TrackerTokenResult> RefreshAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid claimId, TrackerTokenRow claimed, CancellationToken ct)
    {
        try
        {
            var result = await providers.RefreshAsync(claimed.Provider, claimed.RefreshToken!, ct).ConfigureAwait(false);
            // The provider may already have rotated the pair: a cancelled caller must not lose the only copy.
            return await ApplyRefreshAsync(orgId, projectId, connectionId, claimId, claimed, result, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            await ClearClaimBestEffortAsync(orgId, projectId, connectionId, claimId).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Unit B: locks the row again and writes only while it is active and the claim is still ours. A disconnect during
    /// the provider call stores nothing; a revoked grant clears both ciphers, records the audit row and commits together.
    /// </summary>
    private async Task<TrackerTokenResult> ApplyRefreshAsync(
        Guid orgId, Guid projectId, Guid connectionId, Guid claimId, TrackerTokenRow claimed,
        TrackerRefreshResult result, CancellationToken ct)
    {
        await using var scope = await scopes.BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken: ct)
            .ConfigureAwait(false);
        var row = await store.LockForRefreshAsync(projectId, connectionId, ct).ConfigureAwait(false);
        if (row is null)
        {
            // Disconnected while the provider call ran: nothing is stored and the claim went with the disconnect.
            return new TrackerTokenResult.Gone();
        }

        if (row.State != TrackerConnectionState.Active)
        {
            return new TrackerTokenResult.NeedsReauth();
        }

        if (row.RefreshClaimId != claimId)
        {
            // Another caller took the connection over (reconnect, or a lapsed claim); never overwrite its result.
            return new TrackerTokenResult.Unavailable();
        }

        switch (result)
        {
            case TrackerRefreshResult.Refreshed refreshed:
                {
                    var token = refreshed.Token;
                    var stored = await store.StoreRefreshedAsync(
                        projectId, connectionId, row.Provider, claimId,
                        token.AccessToken, token.RefreshToken ?? claimed.RefreshToken!, token.ExpiresAt, token.GrantedScopes,
                        ct).ConfigureAwait(false);
                    await scope.CommitAsync(ct).ConfigureAwait(false);
                    return stored
                        ? new TrackerTokenResult.Usable(row.Provider, token.AccessToken)
                        : new TrackerTokenResult.Unavailable();
                }

            case TrackerRefreshResult.Revoked:
                if (!await RecordNeedsReauthAsync(orgId, projectId, connectionId, row.Provider, claimId, ct).ConfigureAwait(false))
                {
                    return new TrackerTokenResult.Unavailable();
                }

                await scope.CommitAsync(ct).ConfigureAwait(false);
                return new TrackerTokenResult.NeedsReauth();

            default:
                await store.ClearRefreshClaimAsync(projectId, connectionId, claimId, ct).ConfigureAwait(false);
                await scope.CommitAsync(ct).ConfigureAwait(false);
                return new TrackerTokenResult.Unavailable();
        }
    }

    /// <summary>Writes needs_reauth and its audit row inside the caller's open scope and transaction; the caller commits.</summary>
    private async Task<bool> RecordNeedsReauthAsync(
        Guid orgId, Guid projectId, Guid connectionId, TrackerProvider provider, Guid? claimId, CancellationToken ct)
    {
        if (!await store.MarkNeedsReauthAsync(projectId, connectionId, claimId, ct).ConfigureAwait(false))
        {
            return false;
        }

        using var unit = audit.BeginUnit();
        audit.Describe(new AuditObject(
            "tracker_connection",
            connectionId.ToString("D", CultureInfo.InvariantCulture),
            Metadata: new Dictionary<string, string>
            {
                ["provider"] = TrackerProviders.ToWire(provider),
                ["outcome"] = "needs_reauth",
            },
            ProjectId: projectId));
        audit.Record("tracker.connection.needs_reauth", SystemActor);
        await audit.FlushAsync(orgId, db, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Clears our claim after a cancelled provider call. A cleanup failure is swallowed: the claim lapses on its own
    /// after <see cref="ClaimLength"/>, and the caller's cancellation is the outcome that must propagate.
    /// </summary>
    private async Task ClearClaimBestEffortAsync(Guid orgId, Guid projectId, Guid connectionId, Guid claimId)
    {
        try
        {
            await using var scope = await scopes.BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken: CancellationToken.None)
                .ConfigureAwait(false);
            await store.ClearRefreshClaimAsync(projectId, connectionId, claimId, CancellationToken.None).ConfigureAwait(false);
            await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best effort only; the 60 s claim expiry is the backstop.
        }
    }

    private abstract record UnitA
    {
        internal sealed record Done(TrackerTokenResult Result) : UnitA;

        internal sealed record Claimed(Guid ClaimId, TrackerTokenRow Row) : UnitA;

        internal sealed record Busy : UnitA;
    }
}
