namespace Evidgate.Api.OperatorIngress;

/// <summary>
/// What an operator route may do. Every route under the operator ingress names exactly one class; the gate admits
/// a class, never a path, so a route that forgot its class is refused instead of inheriting a neighbour's.
/// </summary>
public enum OperatorAccess
{
    /// <summary>The staff's own session: read it, sign out.</summary>
    Session,

    /// <summary>A platform-wide command that acts on no single tenant.</summary>
    PlatformCommand,

    /// <summary>A read or action on one tenant's data that bypasses the tenant pipeline.</summary>
    TenantScoped,

    /// <summary>A billing read or write.</summary>
    Billing,
}

/// <summary>The access class an operator endpoint declares; the entry flag marks the pre-session sign-in routes.</summary>
/// <param name="Access">The class the gate evaluates.</param>
/// <param name="AnonymousEntry">True for the sign-in start and callback: no session exists yet.</param>
public sealed record OperatorAccessMetadata(OperatorAccess Access, bool AnonymousEntry = false);

/// <summary>Route-builder helpers that attach <see cref="OperatorAccessMetadata"/>.</summary>
public static class OperatorAccessExtensions
{
    /// <summary>Declares the access class of every endpoint the builder produces.</summary>
    public static TBuilder RequireOperatorAccess<TBuilder>(this TBuilder builder, OperatorAccess access)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new OperatorAccessMetadata(access));
    }

    /// <summary>Marks the sign-in entry routes, which answer before any session exists.</summary>
    public static TBuilder AllowOperatorAnonymousEntry<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new OperatorAccessMetadata(OperatorAccess.Session, AnonymousEntry: true));
    }
}
