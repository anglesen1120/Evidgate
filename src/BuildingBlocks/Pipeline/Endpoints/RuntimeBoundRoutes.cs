using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.BuildingBlocks.Pipeline.Endpoints;

/// <summary>
/// Maps a route on the runtime request delegate factory. The compile-time generator, on for the route projects,
/// answers a missing body before any endpoint filter runs and accepts an empty optional typed query value. A route
/// that binds either is mapped here, in a project without the generator, so its public answers do not change.
/// So is a handler that takes the tenant setter (the CI token exchange): generated code would take it outside the
/// publisher allowlist.
/// </summary>
public static class RuntimeBoundRoutes
{
    public static RouteHandlerBuilder MapGetRuntimeBound(
        this IEndpointRouteBuilder routes, [StringSyntax("Route")] string pattern, Delegate handler) =>
        routes.MapGet(pattern, handler);

    public static RouteHandlerBuilder MapPostRuntimeBound(
        this IEndpointRouteBuilder routes, [StringSyntax("Route")] string pattern, Delegate handler) =>
        routes.MapPost(pattern, handler);

    public static RouteHandlerBuilder MapPatchRuntimeBound(
        this IEndpointRouteBuilder routes, [StringSyntax("Route")] string pattern, Delegate handler) =>
        routes.MapPatch(pattern, handler);
}
