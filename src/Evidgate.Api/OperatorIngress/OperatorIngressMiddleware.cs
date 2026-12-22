using Evidgate.Api.Endpoints;
using Evidgate.Api.Middleware;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// The one gate for every <c>/internal/operator</c> route, placed before <see cref="SessionXsrfMiddleware"/> so an
/// operator request never reaches the tenant session path. In order: the request host must be the configured operator
/// origin; the matched endpoint must declare an access class; a staff cookie presented is authenticated and a
/// mutating request must prove the operator origin and its antiforgery pair; finally <see cref="IOperatorGate"/>
/// evaluates the class. Every answer carries <c>Cache-Control: no-store</c>.
/// </summary>
internal sealed class OperatorIngressMiddleware(RequestDelegate next)
{
    private const string NoStore = "no-store";

    /// <summary>Request item that carries the authenticated staff session to the endpoint handlers.</summary>
    internal const string SessionItemKey = "Evidgate.Operator.Session";

    /// <inheritdoc cref="RequestDelegate" />
    public async Task InvokeAsync(
        HttpContext context,
        IOptions<OperatorAuthOptions> options,
        OperatorSessions sessions,
        IOperatorGate gate)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(gate);

        if (!IsOperatorPath(context.Request.Path))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        context.Response.Headers.CacheControl = NoStore;

        if (!MatchesOrigin(context.Request, options.Value.OriginUri))
        {
            await WriteErrorAsync(context, 404, ApiErrorCode.NotFound, "the requested resource does not exist").ConfigureAwait(false);
            return;
        }

        var endpoint = context.GetEndpoint();
        if (endpoint is null)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        var metadata = endpoint.Metadata.GetMetadata<OperatorAccessMetadata>();
        if (metadata is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status403Forbidden, ApiErrorCode.Forbidden,
                "the operator route declares no access class").ConfigureAwait(false);
            return;
        }

        if (!metadata.AnonymousEntry && HasPresentedCookie(context))
        {
            if (!await AuthenticateAsync(context, sessions).ConfigureAwait(false))
            {
                return;
            }

            if (SessionXsrfPolicy.IsMutating(context.Request.Method)
                && !await sessions.ProvesSameOriginAsync(context, context.RequestAborted).ConfigureAwait(false))
            {
                EvidgateTelemetry.RecordSessionAuthOutcome(ApiErrorCode.CsrfFailed);
                await Result.Failure(SessionErrors.CsrfFailed).ToHttpResult(context).ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        if (!await gate.IsOperatorAsync(context).ConfigureAwait(false))
        {
            await DenyAsync(context).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static bool HasPresentedCookie(HttpContext context) =>
        !string.IsNullOrEmpty(context.Request.Cookies[OperatorSessions.CookieName]);

    /// <summary>Case-insensitive prefix test for the operator ingress.</summary>
    internal static bool IsOperatorPath(PathString path) =>
        path.StartsWithSegments(OperatorPaths.Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the request's own <c>Host</c> names the configured operator origin: host compared ignoring case and
    /// the port defaulting to 443. Forwarded headers never take part, and no origin configured matches nothing.
    /// </summary>
    internal static bool MatchesOrigin(HttpRequest request, Uri? origin)
    {
        ArgumentNullException.ThrowIfNull(request);

        return origin is { } configured
            && configured.Scheme == Uri.UriSchemeHttps
            && string.Equals(request.Host.Host, configured.IdnHost, StringComparison.OrdinalIgnoreCase)
            && (request.Host.Port ?? 443) == (configured.Port == -1 ? 443 : configured.Port);
    }

    private static async ValueTask<bool> AuthenticateAsync(HttpContext context, OperatorSessions sessions)
    {
        var authenticated = await sessions.AuthenticateAsync(context, context.RequestAborted).ConfigureAwait(false);
        if (authenticated.Session is { } session)
        {
            context.Items[SessionItemKey] = session;
            return true;
        }

        var refusal = authenticated.Refusal ?? new Error(
            ApiErrorCode.Unauthenticated, "sign in to the operator console", StatusCodes.Status401Unauthorized);
        await Result.Failure(refusal).ToHttpResult(context).ExecuteAsync(context).ConfigureAwait(false);
        return false;
    }

    private static Task DenyAsync(HttpContext context)
    {
        var error = context.User.Identity?.IsAuthenticated == true
            ? new Error(ApiErrorCode.Forbidden, "the request does not carry the platform_operator grant", 403)
            : new Error(ApiErrorCode.Unauthenticated, "the request is not authenticated", 401);

        return WriteErrorAsync(context, error.Status, error.Code, error.Message);
    }

    private static Task WriteErrorAsync(HttpContext context, int status, string code, string message) =>
        ErrorEnvelopeWriter.WriteAsync(context, status, code, message);
}

