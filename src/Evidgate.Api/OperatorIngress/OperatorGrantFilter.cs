using Evidgate.Api.Endpoints;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Operators;

namespace Evidgate.Api.OperatorIngress;

/// <summary>Names shared by the operator routes a support grant opens.</summary>
internal static class SupportOperatorRoutes
{
    /// <summary>The route parameter that names the organization.</summary>
    internal const string OrgParameter = "o";

    /// <summary>The route parameter that names a project, when a route is bound to one.</summary>
    internal const string ProjectParameter = "p";

    /// <summary>Set on every response produced under a grant, with the grant's id.</summary>
    internal const string AccessHeader = "X-Evidgate-Support-Access";
}

/// <summary>
/// Puts one tenant-scoped operator read under the support grant that covers it: one lookup, then the operator
/// principal, the tenant and the grant are published for the handler. The request then runs on the
/// <c>evidgate_operator</c> login, where row-level security admits only what the grant names. It must be added
/// after <see cref="ResultEndpointFilter"/>, which renders its refusals.
/// </summary>
internal sealed class OperatorGrantFilter(
    SupportGrantAccess access,
    IRequestPrincipalSetter principals,
    IRequestTenantContextSetter tenants,
    ISupportReadAccessor grants) : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var http = context.HttpContext;
        var metadata = http.GetEndpoint()?.Metadata.GetMetadata<OperatorAccessMetadata>();
        if (http.Items[OperatorIngressMiddleware.SessionItemKey] is not OperatorSession session
            || metadata is not { Permission: { } permission, ObjectType: { } objectType }
            || RouteId(http, SupportOperatorRoutes.OrgParameter) is not { } orgId)
        {
            return Result.Failure(SupportGrantAccess.NoGrant);
        }

        var projectId = RouteId(http, SupportOperatorRoutes.ProjectParameter);
        var resolved = await access
            .ResolveAsync(session.OperatorId, orgId, projectId, permission, objectType, http.RequestAborted)
            .ConfigureAwait(false);
        if (!resolved.IsSuccess)
        {
            return Result.Failure(resolved.Error!);
        }

        using var principal = principals.Publish(RequestPrincipal.Operator());
        using var tenant = tenants.Publish(orgId, projectId);
        grants.Publish(resolved.Value); // flows down only: the ambient value ends with this async method
        http.Response.Headers[SupportOperatorRoutes.AccessHeader] = resolved.Value.GrantId.ToString("D");

        try
        {
            return await next(context).ConfigureAwait(false);
        }
        catch (SupportGrantEndedException)
        {
            // Raised at commit: the grant ran out while the request was reading, so nothing read is returned.
            http.Response.Headers.Remove(SupportOperatorRoutes.AccessHeader);
            return Result.Failure(SupportGrantAccess.GrantEnded);
        }
    }

    private static Guid? RouteId(HttpContext context, string name) =>
        Guid.TryParse(context.Request.RouteValues[name] as string, out var id) ? id : null;
}
