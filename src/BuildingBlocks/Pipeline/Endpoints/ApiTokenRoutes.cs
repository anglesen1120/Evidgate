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
/// Which routes a project API token may read. By default it reads <c>GET</c>/<c>HEAD</c> routes that name its
/// project in the path and nothing else; it never calls a route that changes state.
/// </summary>
public static class ApiTokenRoutes
{
    /// <summary>Opens a read route that does not name the project in its path.</summary>
    public static TBuilder AllowApiToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ApiTokenRouteMetadata.Allowed);

    /// <summary>Closes a project read route whose answer is computed from more than that project.</summary>
    public static TBuilder DenyApiToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(ApiTokenRouteMetadata.Denied);
}
