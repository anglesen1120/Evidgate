using System.Globalization;
using Evidgate.Api.Endpoints;
using Evidgate.Api.Middleware;
using Evidgate.Api.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Api.Ingress;

/// <summary>What an authenticated request spends before its handler runs, and how a refusal is answered.</summary>
internal static class IngressAdmission
{
    private const string PresignSuffix = "/upload-url";
    private const string UnauthenticatedKey = "evidgate.ingress.unauthenticated";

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
            // The caller's share first: a caller over it must not spend the organization's budget.
            var share = tenant.ProjectId is { } project ? $"p:{project:N}" : Caller(caller);
            refusal = limiter.Refuse(IngressPolicy.CallerPresign, $"{Org(tenant.OrgId)}/{share}")
                ?? limiter.Refuse(IngressPolicy.OrgPresign, Org(tenant.OrgId));
        }

        if (refusal is not { } refused)
        {
            return null;
        }

        SetRetryAfter(context, refused);
        var error = new Error(
            ErrorEnvelopeWriter.CodeForStatus(refused.Status),
            ErrorEnvelopeWriter.MessageForStatus(refused.Status),
            refused.Status);

        return Result.Failure(error).ToHttpResult(context);
    }

    /// <summary>Records that authentication ran and recognized no caller.</summary>
    public static void MarkUnauthenticated(HttpContext context) => context.Items[UnauthenticatedKey] = true;

    public static bool EndedUnauthenticated(HttpContext context) => context.Items.ContainsKey(UnauthenticatedKey);

    /// <summary>Writes a refusal from middleware, where no endpoint result exists.</summary>
    public static Task WriteRefusalAsync(HttpContext context, IngressRefusal refusal)
    {
        SetRetryAfter(context, refusal);
        return ErrorEnvelopeWriter.WriteAsync(
            context,
            refusal.Status,
            ErrorEnvelopeWriter.CodeForStatus(refusal.Status),
            ErrorEnvelopeWriter.MessageForStatus(refusal.Status));
    }

    /// <summary>A route that hands out an upload URL: a POST whose template ends in <c>/upload-url</c>.</summary>
    public static bool IsPresignIssuance(Endpoint? endpoint) =>
        endpoint is RouteEndpoint route
        && route.RoutePattern.RawText is { } pattern
        && pattern.EndsWith(PresignSuffix, StringComparison.Ordinal)
        && route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains(HttpMethods.Post) == true;

    private static void SetRetryAfter(HttpContext context, IngressRefusal refusal) =>
        context.Response.Headers.RetryAfter = refusal.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);

    private static string Org(Guid orgId) => $"o:{orgId:N}";

    private static string Caller(AuthenticatedCaller caller) =>
        caller.Principal.UserId is { } user ? $"u:{user:N}" : $"c:{caller.Principal.CredentialId}";
}
