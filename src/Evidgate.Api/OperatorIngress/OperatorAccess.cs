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
/// <param name="Permission">
/// For a tenant-scoped read or a billing route, the permission a support grant must cover; without one the route stays
/// closed.
/// </param>
/// <param name="ObjectType">What the tenant's audit row says was read; set together with <paramref name="Permission"/>.</param>
/// <param name="SettingsPublish">True for publishing a registered settings group, which a signed-in operator may run.</param>
/// <param name="StaffCommand">True for a named platform command a signed-in operator may run.</param>
public sealed record OperatorAccessMetadata(
    OperatorAccess Access,
    bool AnonymousEntry = false,
    string? Permission = null,
    string? ObjectType = null,
    bool SettingsPublish = false,
    bool StaffCommand = false);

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

    /// <summary>
    /// Opens a tenant-scoped read to an operator who holds a support grant for <paramref name="permission"/>. The
    /// route must be a <c>GET</c> that names the organization as <c>{o}</c>, and must add the grant filter.
    /// </summary>
    public static TBuilder RequireOperatorGrant<TBuilder>(this TBuilder builder, string permission, string objectType)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        ArgumentException.ThrowIfNullOrWhiteSpace(objectType);

        return builder.WithMetadata(
            new OperatorAccessMetadata(OperatorAccess.TenantScoped, Permission: permission, ObjectType: objectType));
    }

    /// <summary>
    /// Opens a billing route of one organization, named as <c>{o}</c>, to a signed-in operator. The route's handler
    /// must have the database check a grant naming <paramref name="permission"/> in the transaction it acts in.
    /// </summary>
    public static TBuilder RequireOperatorBillingGrant<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        return builder.WithMetadata(new OperatorAccessMetadata(OperatorAccess.Billing, Permission: permission));
    }

    /// <summary>
    /// Declares a platform command the gate opens for a signed-in operator. The route names the one change it makes;
    /// a platform command without this, or a settings publish, stays closed.
    /// </summary>
    public static TBuilder RequireOperatorStaffCommand<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new OperatorAccessMetadata(OperatorAccess.PlatformCommand, StaffCommand: true));
    }

    /// <summary>
    /// Declares a settings publish: a platform command the gate opens for a signed-in operator when the route's
    /// <c>{group}</c> is a registered settings group. Every other platform command stays closed.
    /// </summary>
    public static TBuilder RequireOperatorSettingsPublish<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new OperatorAccessMetadata(OperatorAccess.PlatformCommand, SettingsPublish: true));
    }

    /// <summary>Marks the sign-in entry routes, which answer before any session exists.</summary>
    public static TBuilder AllowOperatorAnonymousEntry<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new OperatorAccessMetadata(OperatorAccess.Session, AnonymousEntry: true));
    }
}
