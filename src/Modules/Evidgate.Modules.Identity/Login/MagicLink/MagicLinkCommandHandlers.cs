using System.Diagnostics.CodeAnalysis;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Domain;
using Evidgate.Modules.Identity.Login.Completion;
using Evidgate.Modules.Identity.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Identity.Login.MagicLink;

/// <summary>One request for an e-mailed sign-in link: the raw address, the browser and the correlation ids.</summary>
/// <param name="Email">The raw address from the request body (never logged).</param>
/// <param name="FallbackLocale">The mail language when the account has stored none.</param>
/// <param name="BrowserCookie">The <c>__Host-evidgate_magic</c> value the request already carries, or null.</param>
/// <param name="RequestId">The request id, or null.</param>
/// <param name="TraceId">The trace id, or null.</param>
internal sealed record RequestMagicLinkCommand(
    string? Email,
    string FallbackLocale,
    string? BrowserCookie,
    string? RequestId,
    string? TraceId)
{
    /// <summary>Reveals no member: the address must not reach a log through a formatted command.</summary>
    public override string ToString() => nameof(RequestMagicLinkCommand);
}

/// <summary>
/// The business half of <c>POST /v1/auth/magic-link/request</c>: normalise the address, generate the token, keep or
/// mint the browser secret, make the one <c>magic_link_issue</c> call that decides eligibility and throttle inside the
/// database, and hand the link to the mail seam only when one was issued.
/// </summary>
/// <remarks>
/// Every address — a member, an unknown one, a disabled account, one without a membership, a shared address or a
/// per-address throttled one — takes the same statement and answers the same success (the browser secret the
/// route writes as the magic cookie). Only a malformed address is refused, as 422. A seam that throws is caught
/// here and changes nothing the caller sees: the answer stays 202, the failure is counted, and the log line names
/// only the exception type.
/// </remarks>
/// <param name="secrets">The pepper-derived HMACs.</param>
/// <param name="store">The 0167 definer seam.</param>
/// <param name="logger">Where the fixed seam-failure line lands (never a recipient, link or address).</param>
internal sealed partial class RequestMagicLinkCommandHandler(
    MagicLinkSecrets secrets,
    MagicLinkStore store,
    ILogger<RequestMagicLinkCommandHandler> logger)
{
    /// <summary>Requests one address may make per <see cref="AddressWindowSeconds"/>; known and unknown alike.</summary>
    internal const int PerAddressLimit = 3;

    /// <summary>Length of the per-address throttle window, in seconds.</summary>
    internal const int AddressWindowSeconds = 900;

    /// <summary>Runs the request for <paramref name="command"/>; returns the browser secret on success.</summary>
    /// <param name="command">The raw address and correlation ids.</param>
    /// <param name="mail">The mail seam the issued link is handed to.</param>
    /// <param name="publicBase">The deployment's public base URL, already validated as absolute.</param>
    /// <param name="cancellationToken">Request abort.</param>
    /// <returns>The browser secret to write as the magic cookie, 422 for a malformed address, or 503 on a store fault.</returns>
    internal async ValueTask<Result<string>> HandleAsync(
        RequestMagicLinkCommand command,
        IMagicLinkMail mail,
        Uri publicBase,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(publicBase);

        if (!InviteEmail.TryNormalizeForLogin(command.Email, out var email))
        {
            EvidgateTelemetry.RecordMagicLinkRequest("invalid");

            return Result.Failure<string>(MagicLinkErrors.InvalidField("email", "the email address is not valid"));
        }

        if (!secrets.CanHash)
        {
            return Result.Failure<string>(MagicLinkErrors.ServiceUnavailable);
        }

        var token = MagicLinkToken.Create();
        // A well-formed secret is kept: a resend that stores nothing must not orphan the links already delivered.
        var browserSecret = MagicLinkToken.IsWellFormed(command.BrowserCookie)
            ? command.BrowserCookie!
            : MagicLinkToken.RandomSecret();

        MagicLinkIssueOutcome issued;
        try
        {
            issued = await IssueAsync(command, email, token, browserSecret, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (MagicLinkStore.IsFault(exception, cancellationToken))
        {
            return Result.Failure<string>(MagicLinkErrors.ServiceUnavailable);
        }

        switch (issued.Outcome)
        {
            case "issued":
                var locale = issued.PreferredLocale ?? command.FallbackLocale;
                PostSafely(mail, new MagicLinkMail(issued.Recipient!, locale, BuildLink(publicBase, token)));
                break;

            case "ambiguous":
                // Two accounts share the address: no link goes out (the definer stored no challenge), but the
                // caller sees the same 202, and the ambiguity is counted for operators.
                EvidgateTelemetry.RecordMagicLinkAmbiguousAddress();
                break;

            case "busy":
                LogAuditBusy();
                break;

            default:
                // throttled and ineligible are deliberately indistinguishable from issued to the caller.
                break;
        }

        EvidgateTelemetry.RecordMagicLinkRequest("accepted");

        return Result.Success(browserSecret);
    }

    private ValueTask<MagicLinkIssueOutcome> IssueAsync(
        RequestMagicLinkCommand command,
        string email,
        string token,
        string browserSecret,
        CancellationToken cancellationToken) =>
        store.IssueAsync(
            email,
            secrets.HashAddress(email),
            Guid.CreateVersion7(),
            secrets.HashToken(token),
            secrets.HashBrowser(browserSecret),
            secrets.PepperVersion,
            PerAddressLimit,
            AddressWindowSeconds,
            MagicLinkCookie.LifetimeSeconds,
            command.RequestId,
            command.TraceId,
            cancellationToken);

    private static string BuildLink(Uri publicBase, string token) =>
        publicBase.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/sign-in/magic#t=" + token;

    /// <summary>
    /// Hands the message to the seam; a seam that throws must not change the 202. The exception object and its
    /// message are never logged (they may carry the link or the address); only the exception type name is.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "A mail seam failure is a hand-off fault after the challenge is stored: the route must still "
            + "answer its uniform 202, so every exception family is caught, counted and logged by type name only.")]
    private void PostSafely(IMagicLinkMail mail, MagicLinkMail message)
    {
        try
        {
            mail.Post(message);
        }
        catch (Exception exception)
        {
            EvidgateTelemetry.RecordMagicLinkMail("failed");
            LogMailFailed(exception.GetType().Name);
        }
    }

    [LoggerMessage(
        EventId = 2481,
        Level = LogLevel.Error,
        Message = "Magic-link mail hand-off failed ({ExceptionType}); the request still answers 202")]
    private partial void LogMailFailed(string exceptionType);

    [LoggerMessage(
        EventId = 2482,
        Level = LogLevel.Warning,
        Message = "Magic-link not issued: an audit chain was busy; the request still answers 202")]
    private partial void LogAuditBusy();
}

/// <summary>One verification: the token from the body, the browser cookie and the client metadata for the session.</summary>
/// <param name="Token">The token from the link fragment, or null.</param>
/// <param name="BrowserCookie">The presented <c>__Host-evidgate_magic</c> value, or null.</param>
/// <param name="ClientIpAddress">The client address for the session row.</param>
/// <param name="UserAgent">The user agent for the session row.</param>
/// <param name="PredecessorCookieValue">The session cookie the browser already held, or null.</param>
internal sealed record VerifyMagicLinkCommand(
    string? Token,
    string? BrowserCookie,
    string? ClientIpAddress,
    string? UserAgent,
    string? PredecessorCookieValue)
{
    /// <summary>Reveals no member: the token and cookies must not reach a log through a formatted command.</summary>
    public override string ToString() => nameof(VerifyMagicLinkCommand);
}

/// <summary>
/// The business half of <c>POST /v1/auth/magic-link/verify</c>: hash the token and browser secret, make the one
/// <c>magic_link_consume</c> call, and on <c>ok</c> run the ordinary sign-in's last steps through
/// <see cref="CompleteLoginCommandHandler.IssueKnownUserAsync"/> — no identity row is created or upserted.
/// </summary>
/// <param name="secrets">The pepper-derived HMACs.</param>
/// <param name="store">The 0167 definer seam.</param>
/// <param name="login">The shared audited session issuers.</param>
/// <param name="logger">Where the fixed sign-in-failure line lands (never a token, cookie or address).</param>
internal sealed partial class VerifyMagicLinkCommandHandler(
    MagicLinkSecrets secrets,
    MagicLinkStore store,
    CompleteLoginCommandHandler login,
    ILogger<VerifyMagicLinkCommandHandler> logger)
{
    /// <summary>The audit row's provider name for an e-mail sign-in.</summary>
    internal const string Provider = "email";

    /// <summary>
    /// The last steps of any sign-in for an identified account: active membership, the <c>auth.login</c> audit
    /// row (provider = email), then the session. An account disabled or removed since the consume is refused here.
    /// The challenge is already spent, so a fault answers 401 (ask for a new link), never a retryable 503.
    /// </summary>
    private async ValueTask<Result<SessionTicket>> SignInAsync(
        Guid userId,
        VerifyMagicLinkCommand command,
        CancellationToken cancellationToken)
    {
        Result<SessionTicket> issued;
        try
        {
            issued = await login
                .IssueKnownUserAsync(
                    userId,
                    Provider,
                    command.ClientIpAddress,
                    command.UserAgent,
                    command.PredecessorCookieValue,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
            when (exception is AuditBusyException || MagicLinkStore.IsFault(exception, cancellationToken))
        {
            LogSignInFailed(exception.GetType().Name);

            return Result.Failure<SessionTicket>(MagicLinkErrors.TokenInvalid);
        }

        if (!issued.IsSuccess && issued.Error!.Status >= StatusCodes.Status500InternalServerError)
        {
            LogSignInFailed(issued.Error.Code);

            return Result.Failure<SessionTicket>(MagicLinkErrors.TokenInvalid);
        }

        if (issued.IsSuccess)
        {
            EvidgateTelemetry.RecordMagicLinkVerify("ok");
        }
        else if (string.Equals(issued.Error!.Code, ApiErrorCode.NoMembership, StringComparison.Ordinal))
        {
            EvidgateTelemetry.RecordMagicLinkVerify("no_membership");
        }
        else if (string.Equals(issued.Error!.Code, ApiErrorCode.AccountDisabled, StringComparison.Ordinal))
        {
            EvidgateTelemetry.RecordMagicLinkVerify("disabled");
        }

        return issued;
    }

    /// <summary>Consumes the challenge and, on <c>ok</c>, issues the session.</summary>
    /// <param name="command">The presented token, cookie and session metadata.</param>
    /// <param name="cancellationToken">Request abort.</param>
    /// <returns>The session ticket, or the fixed refusal of the outcome.</returns>
    internal async ValueTask<Result<SessionTicket>> HandleAsync(
        VerifyMagicLinkCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // A truncated or edited link is answered like an unknown one.
        if (!MagicLinkToken.IsWellFormed(command.Token))
        {
            EvidgateTelemetry.RecordMagicLinkVerify("gone");

            return Result.Failure<SessionTicket>(MagicLinkErrors.TokenInvalid);
        }

        if (!secrets.CanHash)
        {
            return Result.Failure<SessionTicket>(MagicLinkErrors.ServiceUnavailable);
        }

        MagicLinkConsumeOutcome consumed;
        try
        {
            consumed = await store
                .ConsumeAsync(
                    secrets.HashToken(command.Token!),
                    secrets.HashBrowser(command.BrowserCookie ?? string.Empty),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (MagicLinkStore.IsFault(exception, cancellationToken))
        {
            return Result.Failure<SessionTicket>(MagicLinkErrors.ServiceUnavailable);
        }

        switch (consumed.Outcome)
        {
            case "ok":
                if (consumed.UserId is not { } userId)
                {
                    throw new InvalidOperationException("magic_link_consume answered ok without a user id");
                }

                return await SignInAsync(userId, command, cancellationToken).ConfigureAwait(false);

            case "wrong_browser":
                EvidgateTelemetry.RecordMagicLinkVerify("wrong_browser");

                return Result.Failure<SessionTicket>(MagicLinkErrors.TokenInvalid);

            case "no_membership":
                EvidgateTelemetry.RecordMagicLinkVerify("no_membership");

                return Result.Failure<SessionTicket>(LoginErrors.NoMembership);

            case "account_disabled":
                EvidgateTelemetry.RecordMagicLinkVerify("disabled");

                return Result.Failure<SessionTicket>(LoginErrors.AccountDisabled);

            default:
                // gone: unknown, expired, replayed or killed — one identical 401.
                EvidgateTelemetry.RecordMagicLinkVerify("gone");

                return Result.Failure<SessionTicket>(MagicLinkErrors.TokenInvalid);
        }
    }

    [LoggerMessage(
        EventId = 2483,
        Level = LogLevel.Error,
        Message = "Magic-link sign-in failed after the link was consumed ({Cause}); a new link is needed")]
    private partial void LogSignInFailed(string cause);
}
