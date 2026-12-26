using System.Globalization;
using Evidgate.Api.Endpoints;
using Evidgate.Api.Middleware;
using Evidgate.Api.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Net.Http.Headers;

namespace Evidgate.Api.Ingress;

/// <summary>What a request on a route that looks credentials up spends, and how a refusal is answered.</summary>
internal static class IngressAdmission
{
    private const string PresignSuffix = "/upload-url";

    /// <summary>
    /// The budget of a read or of an upload-URL issuance, or null when the request is admitted. The partition comes
    /// only from the resolved tenant and the authenticated caller, never from anything else the request names.
    /// </summary>
    public static IResult? RefuseAuthenticated(
        this IngressLimiter limiter,
        HttpContext context,
        AuthenticatedCaller caller,
        ResolvedTenant? tenant)
    {
        var method = context.Request.Method;
        IngressRefusal? refusal = null;

        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
        {
            refusal = limiter.Refuse(IngressPolicy.OrgRead, tenant is null ? Caller(caller) : Org(tenant.OrgId));
        }
        else if (tenant is not null && IsPresignIssuance(context.GetEndpoint()))
        {
            // The caller's share first: a caller over it must not spend the organization's budget. By kind: a
            // member is one person whichever project the route names, a service token's share is its project's,
            // and a hosted job's is its worker's, so it never spends the share of the tenant's own producers.
            var share = caller.Principal.Kind is not (PrincipalKind.Member or PrincipalKind.HostedJob)
                && tenant.ProjectId is { } project
                ? $"p:{project:N}"
                : Caller(caller);
            refusal = limiter.Refuse(IngressPolicy.CallerPresign, $"{Org(tenant.OrgId)}/{share}")
                ?? limiter.Refuse(IngressPolicy.OrgPresign, Org(tenant.OrgId));
        }

        return Answer(context, refusal);
    }

    /// <summary>
    /// Before any credential lookup: the refusal for an address that keeps presenting refused credentials, or
    /// null. Only routes that look a credential up ask, so anonymous and sign-in routes are never turned away.
    /// </summary>
    public static IResult? RefuseGuessing(this IngressLimiter limiter, HttpContext context) =>
        PresentsCredential(context.Request)
            ? Answer(context, limiter.Refuse(IngressPolicy.AuthFailure, AddressOf(limiter, context), permits: 0))
            : null;

    /// <summary>Counts a presented credential the lookup did not accept against the client address.</summary>
    public static void ChargeRefusedCredential(this IngressLimiter limiter, HttpContext context)
    {
        if (PresentsCredential(context.Request))
        {
            limiter.Charge(IngressPolicy.AuthFailure, AddressOf(limiter, context));
        }
    }

    /// <summary>
    /// The same for a refusal that names its reason. A 401 judges the credential: charging the 503 of a session
    /// store outage would keep valid users out after it recovered. A 403 or 404 of a bearer credential is charged
    /// too: only a bearer credential that already proved itself answers it (an API token, which writes an audit row,
    /// or a live agent token, which writes none).
    /// </summary>
    public static void ChargeRefusedCredential(this IngressLimiter limiter, HttpContext context, Error refusal)
    {
        if (refusal.Status == StatusCodes.Status401Unauthorized
            || (refusal.Status is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound
                && context.Request.Headers.ContainsKey(HeaderNames.Authorization)))
        {
            limiter.ChargeRefusedCredential(context);
        }
    }

    public static string AddressOf(IngressLimiter limiter, HttpContext context) =>
        limiter.AddressPartition(ClientIp.LimiterKey(context));

    /// <summary>Writes a refusal from middleware, where no endpoint result exists.</summary>
    public static Task WriteRefusalAsync(HttpContext context, IngressRefusal refusal)
    {
        SetRetryAfter(context, refusal);
        return ErrorEnvelopeWriter.WriteAsync(
            context,
            refusal.Status,
            ErrorEnvelopeWriter.CodeForStatus(refusal.Status),
            ErrorEnvelopeWriter.MessageForStatus(refusal.Status),
            retryable: true);
    }

    /// <summary>A route that hands out an upload URL: a POST whose template ends in <c>/upload-url</c>.</summary>
    public static bool IsPresignIssuance(Endpoint? endpoint) =>
        endpoint is RouteEndpoint route
        && route.RoutePattern.RawText is { } pattern
        && pattern.EndsWith(PresignSuffix, StringComparison.Ordinal)
        && route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Post) == true;

    private static IResult? Answer(HttpContext context, IngressRefusal? refusal)
    {
        if (refusal is not { } refused)
        {
            return null;
        }

        SetRetryAfter(context, refused);
        var error = new Error(
            ErrorEnvelopeWriter.CodeForStatus(refused.Status),
            ErrorEnvelopeWriter.MessageForStatus(refused.Status),
            refused.Status,
            // Clients give up on a 429 or 503 that says it cannot be retried, whatever Retry-After says.
            Retryable: true);

        return Result.Failure(error).ToHttpResult(context);
    }

    private static bool PresentsCredential(HttpRequest request) =>
        request.Headers.ContainsKey(HeaderNames.Authorization) || request.Cookies.ContainsKey(SessionCookieNames.Session);

    private static void SetRetryAfter(HttpContext context, IngressRefusal refusal) =>
        context.Response.Headers.RetryAfter = refusal.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);

    private static string Org(Guid orgId) => $"o:{orgId:N}";

    private static string Caller(AuthenticatedCaller caller) =>
        caller.Principal.UserId is { } user ? $"u:{user:N}" : $"c:{caller.Principal.CredentialId}";
}
