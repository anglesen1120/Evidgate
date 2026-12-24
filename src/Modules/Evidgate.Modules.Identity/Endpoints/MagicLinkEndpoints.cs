using System.Diagnostics;
using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Login.Completion;
using Evidgate.Modules.Identity.Login.MagicLink;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Identity.Endpoints;

/// <summary>
/// <c>POST /v1/auth/magic-link/request</c> and <c>POST /v1/auth/magic-link/verify</c>: the e-mail one-time link
/// sign-in. Both are pre-tenant, anonymous, XSRF-exempt, body-bounded at 2 KiB, <c>application/json</c> only,
/// origin-checked and <c>Cache-Control: no-store</c>.
/// </summary>
/// <remarks>
/// Order on both routes: the origin check first (a foreign page must not spend the visitor's budget), then the
/// client-address limiter, then the configuration check (pepper, and for a request also the mail seam and public
/// base URL), which answers one 503 for every address before the body is read, then the bounded body. A request
/// skips the origin check when there is no public base URL to compare with. Verify deletes the magic cookie only
/// on 204 and 403. No token, link, cookie value or address is logged, counted, echoed or traced.
/// </remarks>
internal static class MagicLinkEndpoints
{
    /// <summary>Largest body accepted: the contract's 2 KiB cap.</summary>
    internal const int MaxBodyBytes = 2048;

    /// <summary>The contract's <c>email</c> maxLength.</summary>
    private const int MaxEmailLength = 320;

    /// <summary>The contract's <c>token</c> maxLength.</summary>
    private const int MaxTokenLength = 512;

    private const string NoStore = "no-store";

    private const string RequestLimiterPrefix = "magic-link-request:";
    private const string VerifyLimiterPrefix = "magic-link-verify:";

    private const string RefusalMessage = "too many sign-in attempts; retry later";

    private const string EmailField = "email";
    private const string TokenField = "token";

    /// <summary>Maps both routes onto the login group and returns it.</summary>
    /// <param name="group">The <c>/v1/auth</c> group <see cref="LoginEndpoints"/> built.</param>
    /// <returns>The same group.</returns>
    internal static RouteGroupBuilder Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapPost("/magic-link/request", RequestAsync)
            .WithJsonBodyLimit()
            .WithMetadata(XsrfExemptMetadata.Instance)
            .Produces(StatusCodes.Status202Accepted)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Request an e-mailed one-time sign-in link (202, the same answer for every address)");

        group.MapPost("/magic-link/verify", VerifyAsync)
            .WithJsonBodyLimit()
            .WithMetadata(XsrfExemptMetadata.Instance)
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status200OK)
            .WithSummary("Verify an e-mailed one-time sign-in link token and issue a session (204)");

        return group;
    }

    private static async Task<Result> RequestAsync(
        HttpContext context,
        ExchangeRateLimiter limiter,
        MagicLinkSecrets secrets,
        IOptions<LoginOptions> loginOptions,
        RequestMagicLinkCommandHandler handler,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = NoStore;

        // Before the limiter: a foreign page must not be able to use up the visitor's per-IP budget. Without a
        // public base URL nothing can be compared; that is missing configuration, answered 503 below.
        var login = loginOptions.Value;
        var publicBase = OriginCheck.PublicBaseUri(login);
        if (publicBase is not null && OriginCheck.Refused(context, login) is { } foreign)
        {
            return Result.Failure(foreign);
        }

        if (await ThrottleRequestAsync(context, limiter, cancellationToken).ConfigureAwait(false) is { } throttled)
        {
            return Result.Failure(throttled);
        }

        // One 503 for every address while the configuration is incomplete, before the body is read.
        if (await RequestConfigurationAsync(context.RequestServices, secrets, login, cancellationToken)
                .ConfigureAwait(false) is not var (configuredBase, mail))
        {
            return Result.Failure(MagicLinkErrors.Unavailable(context, login));
        }

        var (email, bodyError) = await ReadFieldAsync(context, EmailField, MaxEmailLength, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            EvidgateTelemetry.RecordMagicLinkRequest("invalid");

            return Result.Failure(bodyError);
        }

        var command = new RequestMagicLinkCommand(
            email,
            AcceptedLocale(context.Request),
            context.Request.Cookies[MagicLinkCookie.Name],
            Activity.Current?.GetBaggageItem(AuditTrail.RequestIdBaggage),
            Activity.Current?.TraceId.ToString());

        return await AnswerRequestAsync(context, handler, command, mail, configuredBase, login, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Whether <c>POST /v1/auth/magic-link/request</c> would get past its configuration check: a usable public
    /// base URL, a pepper and an available mail seam. It reads at most the mail settings this process has not
    /// applied yet, makes no outbound call, and names no missing piece, so the sign-in page's provider list can
    /// offer the form without learning why it is off.
    /// </summary>
    /// <param name="services">The request's services.</param>
    /// <param name="secrets">The magic-link pepper holder.</param>
    /// <param name="login">The login options.</param>
    /// <param name="cancellationToken">The request's cancellation.</param>
    /// <returns>True when the request route would not answer 503 for configuration.</returns>
    internal static async ValueTask<bool> IsRequestConfiguredAsync(
        IServiceProvider services, MagicLinkSecrets secrets, LoginOptions login, CancellationToken cancellationToken) =>
        await RequestConfigurationAsync(services, secrets, login, cancellationToken).ConfigureAwait(false) is not null;

    private static async ValueTask<(Uri PublicBase, IMagicLinkMail Mail)?> RequestConfigurationAsync(
        IServiceProvider services, MagicLinkSecrets secrets, LoginOptions login, CancellationToken cancellationToken) =>
        OriginCheck.PublicBaseUri(login) is { } publicBase
        && secrets.CanHash
        && services.GetService<IMagicLinkMail>() is { } mail
        && await mail.IsAvailableAsync(cancellationToken).ConfigureAwait(false)
            ? (publicBase, mail)
            : null;

    private static async Task<Error?> ThrottleRequestAsync(
        HttpContext context,
        ExchangeRateLimiter limiter,
        CancellationToken cancellationToken)
    {
        var throttled = await RateLimitGate.AcquireAsync(
            context,
            limiter,
            RateSurface.MagicLinkRequest,
            RequestLimiterPrefix + ClientIp.LimiterKey(context),
            cost: 1,
            RefusalMessage,
            cancellationToken).ConfigureAwait(false);
        if (throttled?.Status == StatusCodes.Status429TooManyRequests)
        {
            EvidgateTelemetry.RecordMagicLinkRequest("throttled_ip");
        }

        return throttled;
    }

    private static async Task<Result> AnswerRequestAsync(
        HttpContext context,
        RequestMagicLinkCommandHandler handler,
        RequestMagicLinkCommand command,
        IMagicLinkMail mail,
        Uri publicBase,
        LoginOptions login,
        CancellationToken cancellationToken)
    {
        var result = await handler
            .HandleAsync(command, mail, publicBase, cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return result.Error!.Status == StatusCodes.Status503ServiceUnavailable
                ? Result.Failure(MagicLinkErrors.Unavailable(context, login))
                : Result.Failure(result.Error!);
        }

        MagicLinkCookie.Write(context, result.Value);

        return Result.Success(new MagicLinkAccepted(), StatusCodes.Status202Accepted);
    }

    private static async Task<Result> VerifyAsync(
        HttpContext context,
        ExchangeRateLimiter limiter,
        MagicLinkSecrets secrets,
        IOptions<LoginOptions> loginOptions,
        VerifyMagicLinkCommandHandler handler,
        LoginSessionCompletion completion,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = NoStore;

        var login = loginOptions.Value;
        if (OriginCheck.Refused(context, login) is { } foreign)
        {
            return Result.Failure(foreign);
        }

        var throttled = await RateLimitGate.AcquireAsync(
            context,
            limiter,
            RateSurface.MagicLinkVerify,
            VerifyLimiterPrefix + ClientIp.LimiterKey(context),
            cost: 1,
            RefusalMessage,
            cancellationToken).ConfigureAwait(false);
        if (throttled is not null)
        {
            return Result.Failure(throttled);
        }

        if (!secrets.CanHash)
        {
            return Result.Failure(MagicLinkErrors.Unavailable(context, login));
        }

        var (token, bodyError) = await ReadFieldAsync(context, TokenField, MaxTokenLength, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return Result.Failure(bodyError);
        }

        return await SignInAsync(context, VerifyCommand(context, token), handler, completion, cancellationToken)
            .ConfigureAwait(false);
    }

    private static VerifyMagicLinkCommand VerifyCommand(HttpContext context, string? token) =>
        new(
            token,
            context.Request.Cookies[MagicLinkCookie.Name],
            ClientIp.Text(context),
            context.Request.Headers.UserAgent.Count == 0 ? null : context.Request.Headers.UserAgent.ToString(),
            context.Request.Cookies[SessionCookieNames.Session]);

    private static async Task<Result> SignInAsync(
        HttpContext context,
        VerifyMagicLinkCommand command,
        VerifyMagicLinkCommandHandler handler,
        LoginSessionCompletion completion,
        CancellationToken cancellationToken)
    {
        var issued = await completion
            .CompleteAsync<SessionTicket>(
                requestToken => handler.HandleAsync(command, requestToken),
                ticket => ticket,
                context,
                cancellationToken)
            .ConfigureAwait(false);

        // Deleted only once the browser's link is spent (success, or a 403 after consume). A 401 keeps it: the
        // same secret still opens the other live links of this browser.
        if (issued.IsSuccess || issued.Error!.Status == StatusCodes.Status403Forbidden)
        {
            MagicLinkCookie.Delete(context);
        }

        return issued.IsSuccess
            ? Result.Success(StatusCodes.Status204NoContent)
            : Result.Failure(issued.Error!);
    }

    /// <summary>Reads the bounded JSON object body and its one string member, within the contract's length.</summary>
    private static async Task<(string? Value, Error? Error)> ReadFieldAsync(
        HttpContext context,
        string field,
        int maxLength,
        CancellationToken cancellationToken)
    {
        var (body, bodyError) = await BoundedJsonBody.ReadAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);
        if (bodyError is not null)
        {
            return (null, bodyError);
        }

        using (body)
        {
            if (body!.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, MagicLinkErrors.InvalidBody("the request body must be a JSON object"));
            }

            var (value, fieldError) = ReadStringField(body.RootElement, field);
            if (fieldError is null && value is { Length: var length } && length > maxLength)
            {
                return (null, MagicLinkErrors.InvalidField(field, $"the {field} is too long"));
            }

            return (value, fieldError);
        }
    }

    /// <summary>
    /// One string member of a JSON object body, matched case-insensitively (the serializer's rule). An absent
    /// member, an explicit null or a non-string value is 422 with the field named.
    /// </summary>
    private static (string? Value, Error? Error) ReadStringField(JsonElement body, string field)
    {
        string? value = null;

        foreach (var property in body.EnumerateObject())
        {
            if (!string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                return (null, MagicLinkErrors.InvalidField(field, $"the {field} must be a string"));
            }

            value = property.Value.GetString();
        }

        if (string.IsNullOrEmpty(value))
        {
            return (null, MagicLinkErrors.InvalidField(field, $"the {field} is required"));
        }

        return (value, null);
    }

    /// <summary>The mail language for an account with no stored one: the browser's best of vi/en, else vi.</summary>
    private static string AcceptedLocale(HttpRequest request)
    {
        foreach (var language in request.GetTypedHeaders().AcceptLanguage.OrderByDescending(tag => tag.Quality ?? 1))
        {
            if (language.Value.StartsWith("vi", StringComparison.OrdinalIgnoreCase))
            {
                return "vi";
            }

            if (language.Value.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return "en";
            }
        }

        return "vi";
    }

    /// <summary>The 202 body: an empty JSON object. No member, so nothing about the address or link can be echoed.</summary>
    internal sealed record MagicLinkAccepted();
}
