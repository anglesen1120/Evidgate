using Evidgate.BuildingBlocks.Persistence.PlatformSettings;
using Evidgate.Modules.Identity.Operators;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// Decides whether a request to the operator ingress may run its endpoint. The ingress middleware has already
/// checked the host and the endpoint's access class and, when the request carries a staff cookie, authenticated it.
/// </summary>
public interface IOperatorGate
{
    /// <summary>True when <paramref name="httpContext"/> may reach the endpoint it matched.</summary>
    ValueTask<bool> IsOperatorAsync(HttpContext httpContext);
}

/// <summary>
/// The real gate, for requests the staff session authenticated. It admits the <see cref="OperatorAccess.Session"/>
/// class, a publish of a registered settings group, a platform command declared as a staff command, and a
/// tenant-scoped <c>GET</c> that declares the permission a support grant must cover and names its organization; the
/// grant itself is checked by the route's filter. Everything else stays closed: a route that declares no permission,
/// every other write, billing and every other platform command. Tests substitute their own
/// <see cref="IOperatorGate"/>.
/// </summary>
internal sealed class StaffSessionOperatorGate(IOptions<OperatorAuthOptions> options, IPlatformSettings settings)
    : IOperatorGate
{
    /// <inheritdoc />
    public ValueTask<bool> IsOperatorAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var metadata = httpContext.GetEndpoint()?.Metadata.GetMetadata<OperatorAccessMetadata>();
        if (metadata is null)
        {
            return ValueTask.FromResult(false);
        }

        if (metadata.AnonymousEntry)
        {
            return ValueTask.FromResult(true);
        }

        var signedIn = httpContext.User.Identity is { IsAuthenticated: true, AuthenticationType: OperatorSessions.AuthenticationType };

        return ValueTask.FromResult(signedIn
            && (metadata.Access == OperatorAccess.Session
                || metadata is { Access: OperatorAccess.PlatformCommand, StaffCommand: true }
                || IsSettingsPublish(httpContext, metadata)
                || IsGrantedRead(httpContext, metadata)));
    }

    private bool IsSettingsPublish(HttpContext context, OperatorAccessMetadata metadata) =>
        metadata is { Access: OperatorAccess.PlatformCommand, SettingsPublish: true }
        && context.Request.RouteValues[PlatformSettingsOperatorRoutes.GroupParameter] is string group
        && settings.Find(group) is not null;

    private bool IsGrantedRead(HttpContext context, OperatorAccessMetadata metadata) =>
        metadata is { Access: OperatorAccess.TenantScoped, Permission: not null, ObjectType: not null }
        && HttpMethods.IsGet(context.Request.Method)
        && context.GetEndpoint() is RouteEndpoint route
        && route.RoutePattern.Parameters.Any(parameter => parameter.Name == SupportOperatorRoutes.OrgParameter)
        && !string.IsNullOrWhiteSpace(options.Value.DataConnectionString);
}
