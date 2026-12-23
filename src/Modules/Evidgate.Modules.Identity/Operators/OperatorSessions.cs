using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Sessions;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Evidgate.Modules.Identity.Operators;

/// <summary>Who the request is: exactly one of the two is set.</summary>
internal sealed record OperatorAuthentication(OperatorSession? Session, Error? Refusal);

/// <summary>
/// The staff session as a request sees it: its own host-only cookie, a token of which the database keeps a
/// peppered hash only, the server-side list checked on every use, and the antiforgery pair bound to the
/// session id. A customer cookie or bearer token is never read here.
/// </summary>
internal sealed class OperatorSessions(
    IOptions<OperatorAuthOptions> options,
    OperatorSessionStore store,
    SessionSecrets secrets,
    IAntiforgery antiforgery,
    TimeProvider clock)
{
    /// <summary>The staff session cookie.</summary>
    internal const string CookieName = "__Host-evidgate_operator";

    /// <summary>The authentication type of an operator principal.</summary>
    internal const string AuthenticationType = "Evidgate.OperatorSession";

    private const int TokenBytes = 32;

    /// <summary>Separates these hashes from customer session hashes made with the same pepper.</summary>
    private const string HashDomain = "operator-session:";

    private static readonly int TokenLength = Base64Url.GetEncodedLength(TokenBytes);

    private static readonly Error Unauthenticated = new(
        ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized);

    private static readonly Error Unavailable = new(
        ApiErrorCode.Unavailable, "the operator session store is not available; retry shortly", StatusCodes.Status503ServiceUnavailable, Retryable: true);

    /// <summary>Whether a session can be opened or used at all.</summary>
    internal bool IsAvailable => options.Value.IsConfigured && secrets.CanHash;

    /// <summary>Reads the staff cookie and asks the store; on success the request carries the operator principal.</summary>
    internal async ValueTask<OperatorAuthentication> AuthenticateAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!IsAvailable || PresentedHashes(context) is not { } hashes)
        {
            return new OperatorAuthentication(null, Unauthenticated);
        }

        OperatorSession? session;
        try
        {
            session = await store.UseAsync(hashes, cancellationToken).ConfigureAwait(false);
        }
        catch (NpgsqlException)
        {
            return new OperatorAuthentication(null, Unavailable);
        }
        catch (TimeoutException)
        {
            return new OperatorAuthentication(null, Unavailable);
        }

        if (session is null)
        {
            return new OperatorAuthentication(null, Unauthenticated);
        }

        context.User = Principal(session.OperatorId);
        SessionAntiforgeryDataProvider.PublishPresented(context, session.SessionId);

        return new OperatorAuthentication(session, null);
    }

    /// <summary>
    /// Opens a session for the verified identity and, when the list admits it, writes the session cookie and
    /// the antiforgery pair. The session the browser already presented ends.
    /// </summary>
    internal async Task<OperatorOpenResult> OpenAsync(
        HttpContext context, string issuer, string subject, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenBytes));
        var result = await store
            .OpenAsync(issuer, subject, secrets.HashCurrent(Material(token)).Hash, PresentedHashes(context) ?? [], cancellationToken)
            .ConfigureAwait(false);

        if (result.Session is not { } session)
        {
            return result;
        }

        var lifetime = session.AbsoluteExpiresAt - clock.GetUtcNow();
        context.Response.Cookies.Append(CookieName, token, Attributes(httpOnly: true, lifetime));

        // The pair names the signed-in principal, so it must be issued with that principal on the request.
        context.User = Principal(session.OperatorId);
        SessionAntiforgeryDataProvider.PublishIssuance(context, session.SessionId);
        SessionAntiforgeryDataProvider.Issue(context, antiforgery, lifetime);

        return result;
    }

    /// <summary>
    /// Revokes the presented session on the server and drops the browser's cookies. When the store cannot
    /// revoke, the cookies stay so the caller can retry and the refusal says so.
    /// </summary>
    internal async Task<Error?> SignOutAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsAvailable && PresentedHashes(context) is { } hashes)
        {
            try
            {
                await store.SignOutAsync(hashes, cancellationToken).ConfigureAwait(false);
            }
            catch (NpgsqlException)
            {
                return Unavailable;
            }
            catch (TimeoutException)
            {
                return Unavailable;
            }
        }

        context.Response.Cookies.Delete(CookieName, Attributes(httpOnly: true, maxAge: null));
        context.Response.Cookies.Delete(SessionCookieNames.Xsrf, Attributes(httpOnly: false, maxAge: null));
        return null;
    }

    /// <summary>
    /// Whether an authenticated mutation came from the operator console itself: the <c>Origin</c> header is the
    /// operator origin and the antiforgery pair is the one issued for this session.
    /// </summary>
    internal async ValueTask<bool> ProvesSameOriginAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return options.Value.OriginUri is { } origin
            && string.Equals(context.Request.Headers.Origin, origin.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase)
            && await SessionXsrfPolicy.ValidatesAsync(context, antiforgery, cancellationToken).ConfigureAwait(false);
    }

    internal byte[][]? PresentedHashes(HttpContext context)
    {
        var token = context.Request.Cookies[CookieName];

        return secrets.CanHash && token is not null && token.Length == TokenLength && Base64Url.IsValid(token)
            ? [.. secrets.Candidates(Material(token)).Select(candidate => candidate.Hash)]
            : null;
    }

    private static byte[] Material(string token) => Encoding.ASCII.GetBytes(HashDomain + token);

    private static ClaimsPrincipal Principal(Guid operatorId) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, operatorId.ToString("D"))], AuthenticationType));

    private static CookieOptions Attributes(bool httpOnly, TimeSpan? maxAge) => new()
    {
        HttpOnly = httpOnly,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = SessionCookieNames.HostCookiePath,
        IsEssential = true,
        MaxAge = maxAge,
    };
}
