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
/// class, a publish of a registered settings group, a platform command declared as a staff command, a
/// tenant-scoped <c>GET</c> that declares the permission a support grant must cover and names its organization, and a
/// billing route that declares such a permission and names its organization. The grant itself is checked by the
/// route's filter, or for billing by the database function the route calls. Everything else stays closed: a route that
/// declares no permission, every other write, every other billing route and every other platform command. Tests
/// substitute their own <see cref="IOperatorGate"/>.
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
                || IsGrantedRead(httpContext, metadata)
                || IsGrantedBilling(httpContext, metadata)));
    }

    private bool IsSettingsPublish(HttpContext context, OperatorAccessMetadata metadata) =>
        metadata is { Access: OperatorAccess.PlatformCommand, SettingsPublish: true }
        && context.Request.RouteValues[PlatformSettingsOperatorRoutes.GroupParameter] is string group
        && settings.Find(group) is not null;

    private bool IsGrantedRead(HttpContext context, OperatorAccessMetadata metadata) =>
        metadata is { Access: OperatorAccess.TenantScoped, Permission: not null, ObjectType: not null }
        && HttpMethods.IsGet(context.Request.Method)
        && NamesOrganization(context)
        && !string.IsNullOrWhiteSpace(options.Value.DataConnectionString);

    // Switched off with the data connection, like every other tenant-scoped use of a support grant.
    private bool IsGrantedBilling(HttpContext context, OperatorAccessMetadata metadata) =>
        metadata is { Access: OperatorAccess.Billing, Permission: not null }
        && NamesOrganization(context)
        && !string.IsNullOrWhiteSpace(options.Value.DataConnectionString);

    private static bool NamesOrganization(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint route
        && route.RoutePattern.Parameters.Any(parameter => parameter.Name == SupportOperatorRoutes.OrgParameter);
}
