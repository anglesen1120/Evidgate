using Microsoft.AspNetCore.Builder;

namespace Evidgate.BuildingBlocks.Pipeline.Endpoints;

/// <summary>A route's own answer to a project API token, overriding the default for its shape.</summary>
public sealed class ApiTokenRouteMetadata
{
    private ApiTokenRouteMetadata(bool open) => Open = open;

    /// <summary>The route's handler itself confines every row it returns to the caller's project.</summary>
    public static ApiTokenRouteMetadata Allowed { get; } = new(true);

    /// <summary>The route's answer reaches beyond its project.</summary>
    public static ApiTokenRouteMetadata Denied { get; } = new(false);

    /// <summary>True when a token may read the route.</summary>
    public bool Open { get; }
}

/// <summary>
/// A route that changes state and has been reviewed for use by a project API token. Kept apart from
/// <see cref="ApiTokenRouteMetadata"/> so that opening a read can never open a write.
/// </summary>
public sealed class ApiTokenWriteMetadata
{
    private ApiTokenWriteMetadata()
    {
    }

    /// <summary>The one instance a route carries.</summary>
    public static ApiTokenWriteMetadata Allowed { get; } = new();
}

/// <summary>
/// Which routes a project API token may call. By default it reads <c>GET</c>/<c>HEAD</c> routes that name its
/// project in the path; it calls a route that changes state only when that route says so with
/// <see cref="AllowApiTokenWrite"/>.
/// </summary>
public static class ApiTokenRoutes
{
    /// <summary>Opens a read route that does not name the project in its path.</summary>
    public static TBuilder AllowApiToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ApiTokenRouteMetadata.Allowed);

    /// <summary>
    /// Opens a route that changes state, and names the project in its path, to a token. It is the only way a
    /// non-read route admits a token; the route's permission and project checks still apply, and
    /// <see cref="DenyApiToken"/> wins over it.
    /// </summary>
    public static TBuilder AllowApiTokenWrite<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ApiTokenWriteMetadata.Allowed);

    /// <summary>Closes a project read route whose answer is computed from more than that project.</summary>
    public static TBuilder DenyApiToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ApiTokenRouteMetadata.Denied);
}
