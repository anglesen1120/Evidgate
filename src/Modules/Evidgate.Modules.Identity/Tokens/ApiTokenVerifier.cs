using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>The answer for one presented token: a caller or a refusal, never both.</summary>
internal sealed record ApiTokenVerdict(AuthenticatedCaller? Caller, Error? Refusal);

/// <summary>
/// Verifies an API token. The secret is checked before anything about the token is told apart, so only its holder
/// learns that it is expired, revoked or outside a route.
/// </summary>
internal sealed partial class ApiTokenVerifier(
    ApiTokenStore store,
    CiSecrets secrets,
    IApiTokenDenialAudit denials,
    ILogger<ApiTokenVerifier> logger)
{
    private static readonly byte[] NoSuchHash = new byte[32];

    private static readonly Error Unknown = Unauthorized(ApiErrorCode.TokenUnknown, "no such token");
    private static readonly Error Revoked = Unauthorized(ApiErrorCode.TokenRevoked, "the token was revoked");
    private static readonly Error Expired = Unauthorized(ApiErrorCode.TokenExpired, "the token expired");

    public async ValueTask<ApiTokenVerdict> VerifyAsync(
        string token,
        ApiTokenRoute route,
        CancellationToken cancellationToken)
    {
        var parsed = ApiTokenFormat.TryParse(token, out var prefix, out var secret);
        var bytes = CiSecrets.Bytes(secret);

        var found = parsed
            ? await store.ResolveAsync(prefix, cancellationToken).ConfigureAwait(false)
            : null;
        Guid? routeProject = Guid.TryParse(route.ProjectSegment, out var segment) ? segment : null;
        var row = found is null
            ? null
            : await store.ReadAsync(found, routeProject, cancellationToken).ConfigureAwait(false);

        // Evaluated first and unconditionally: an unknown prefix costs the same HMAC as a wrong secret.
        if (!SecretMatches(row, bytes) || found is null || row is null)
        {
            EvidgateTelemetry.RecordApiTokenAuth("unknown");
            return new ApiTokenVerdict(null, Unknown);
        }

        return await ProvenAsync(found, row, route, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<ApiTokenVerdict> ProvenAsync(
        ApiTokenResolution token,
        ApiTokenRow row,
        ApiTokenRoute route,
        CancellationToken cancellationToken)
    {
        var tokenId = token.TokenId.ToString("D");
        Activity.Current?.SetTag("token.id", tokenId);

        var (outcome, reason, refusal) = token.Status switch
        {
            "revoked" => ("revoked", Revoked.Code, Revoked),
            "expired" => ("expired", Expired.Code, Expired),
            _ when !row.Live => ("creator_inactive", "creator_inactive", Revoked),
            _ => RouteRefusal(route, token, row),
        };

        if (refusal is not null)
        {
            EvidgateTelemetry.RecordApiTokenAuth(outcome);
            await denials
                .RecordAsync(token.OrgId, token.ProjectId, tokenId, reason, cancellationToken)
                .ConfigureAwait(false);
            return new ApiTokenVerdict(null, refusal);
        }

        if (row.TouchDue)
        {
            await TouchAsync(token, cancellationToken).ConfigureAwait(false);
        }

        var effective = row.Permissions
            .Intersect(row.CreatorPermissions, StringComparer.Ordinal)
            .Where(static code => !Permissions.TokenDenied.Contains(code))
            .ToArray();

        EvidgateTelemetry.RecordApiTokenAuth("accepted");
        var principal = RequestPrincipal.ApiToken(token.TokenId, token.ProjectId, effective);
        return new ApiTokenVerdict(new AuthenticatedCaller(principal, token.OrgId, token.ProjectId), null);
    }

    private static (string Outcome, string Reason, Error? Refusal) RouteRefusal(
        ApiTokenRoute route,
        ApiTokenResolution token,
        ApiTokenRow row)
    {
        var refusal = ApiTokenRouteRules.Refuse(route, token.OrgId, token.ProjectId, row.RouteProjectVisible);
        return ("denied", refusal?.Code ?? string.Empty, refusal);
    }

    private bool SecretMatches(ApiTokenRow? row, byte[] secret)
    {
        var actual = row is null ? null : secrets.HashWithVersion(row.PepperVersion, secret);
        if (actual is not null)
        {
            return CryptographicOperations.FixedTimeEquals(actual, row!.TokenHmac);
        }

        // Unknown prefix or retired pepper: spend the same HMAC against a value nothing hashes to.
        if (secrets.CanHash)
        {
            _ = CryptographicOperations.FixedTimeEquals(secrets.HashCurrent(secret).Hash, NoSuchHash);
        }

        return false;
    }

    // Bookkeeping only: losing one stamp must not fail a read the token is entitled to.
    private async ValueTask TouchAsync(ApiTokenResolution token, CancellationToken cancellationToken)
    {
        try
        {
            await store.TouchAsync(token, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or TimeoutException)
        {
            LogTouchFailed(logger, token.TokenId, exception);
        }
    }

    private static Error Unauthorized(string code, string message) => new(code, message, 401);

    [LoggerMessage(EventId = 2450, Level = LogLevel.Warning, Message = "last_used_at of API token {TokenId} was not written")]
    private static partial void LogTouchFailed(ILogger logger, Guid tokenId, Exception exception);
}
