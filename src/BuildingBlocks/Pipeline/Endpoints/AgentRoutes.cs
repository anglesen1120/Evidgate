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

/// <summary>A route that has been reviewed for use by a hosted worker's own token.</summary>
public sealed class HostedWorkerRouteMetadata
{
    private HostedWorkerRouteMetadata()
    {
    }

    /// <summary>The one instance a route carries.</summary>
    public static HostedWorkerRouteMetadata Allowed { get; } = new();
}

/// <summary>A route that has been reviewed for use by a hosted job token.</summary>
public sealed class HostedJobRouteMetadata
{
    private HostedJobRouteMetadata()
    {
    }

    /// <summary>The one instance a route carries.</summary>
    public static HostedJobRouteMetadata Allowed { get; } = new();
}

/// <summary>
/// Which routes an agent or hosted token may call: none, unless the route says so for that kind of token. The route's
/// permission check still applies, and its handler confines what it touches to the agent's pool or the token's job.
/// </summary>
public static class AgentRoutes
{
    /// <summary>Opens the route to agent tokens.</summary>
    public static TBuilder AllowAgent<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(AgentRouteMetadata.Allowed);

    /// <summary>Opens the route to a hosted worker's own token.</summary>
    public static TBuilder AllowHostedWorker<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(HostedWorkerRouteMetadata.Allowed);

    /// <summary>Opens the route to hosted job tokens; being open to agents does not open it to them.</summary>
    public static TBuilder AllowHostedJob<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(HostedJobRouteMetadata.Allowed);
}
