using Microsoft.AspNetCore.Builder;

namespace Evidgate.BuildingBlocks.Pipeline.Endpoints;

/// <summary>Marks a route whose handler itself confines every row it returns to the caller's project.</summary>
public sealed class AllowApiTokenMetadata
{
    /// <summary>The shared instance.</summary>
    public static AllowApiTokenMetadata Instance { get; } = new();

    private AllowApiTokenMetadata()
    {
    }
}

/// <summary>
/// Opens a route to project API tokens. Without the mark a token reaches only <c>GET</c>/<c>HEAD</c> routes that
/// name its project in the path; no route that changes state may carry it.
/// </summary>
public static class ApiTokenRoutes
{
    public static TBuilder AllowApiToken<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(AllowApiTokenMetadata.Instance);
}
