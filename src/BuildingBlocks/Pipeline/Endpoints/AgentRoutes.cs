using Microsoft.AspNetCore.Builder;

namespace Evidgate.BuildingBlocks.Pipeline.Endpoints;

/// <summary>A route that has been reviewed for use by a self-hosted agent's token.</summary>
public sealed class AgentRouteMetadata
{
    private AgentRouteMetadata()
    {
    }

    /// <summary>The one instance a route carries.</summary>
    public static AgentRouteMetadata Allowed { get; } = new();
}

/// <summary>
/// Which routes an agent token may call: none, unless the route says so. The route's permission check still applies,
/// and its handler confines what it touches to the agent's pool.
/// </summary>
public static class AgentRoutes
{
    /// <summary>Opens the route to agent tokens.</summary>
    public static TBuilder AllowAgent<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(AgentRouteMetadata.Allowed);
}
