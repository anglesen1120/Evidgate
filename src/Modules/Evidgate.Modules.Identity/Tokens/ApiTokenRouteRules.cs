using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Identity.Tokens;

/// <summary>What the matched route says about one request: its method, mark and path ids.</summary>
/// <param name="IsRead">True for <c>GET</c> and <c>HEAD</c>.</param>
/// <param name="Mark">The route's explicit answer to API tokens, or null for the default of its shape.</param>
/// <param name="OrgSegment">The route's <c>{o}</c>, when it has one.</param>
/// <param name="ProjectSegment">The route's <c>{p}</c>, when it has one.</param>
/// <param name="WriteMarked">True when the route carries the explicit write opening.</param>
internal sealed record ApiTokenRoute(
    bool IsRead,
    bool? Mark,
    string? OrgSegment,
    string? ProjectSegment,
    bool WriteMarked = false);

/// <summary>Which routes a verified API token may call; everything not named here is refused.</summary>
internal static class ApiTokenRouteRules
{
    internal static readonly Error NotFound = Error.NotFound("no such resource");

    private static readonly Error OtherProject = Error.Denied(
        ApiErrorCode.TokenScopeMismatch, "the token is bound to another project");

    private static readonly Error Closed = Error.Denied(
        ApiErrorCode.PermissionDenied, "this route is not open to API tokens");

    /// <summary>The refusal of <paramref name="route"/> for a token of that org and project, or null to admit it.</summary>
    /// <param name="route">The matched route.</param>
    /// <param name="orgId">The token's organization.</param>
    /// <param name="projectId">The token's project.</param>
    /// <param name="routeProjectVisible">Whether the route's project exists in the token's organization.</param>
    public static Error? Refuse(ApiTokenRoute route, Guid orgId, Guid projectId, bool routeProjectVisible)
    {
        // Another organization answers as every other foreign id does.
        if (route.OrgSegment is not null && !(Guid.TryParse(route.OrgSegment, out var org) && org == orgId))
        {
            return NotFound;
        }

        if (route.ProjectSegment is not null
            && !(Guid.TryParse(route.ProjectSegment, out var project) && project == projectId))
        {
            return routeProjectVisible ? OtherProject : NotFound;
        }

        // A deny wins over every opening, and a write opens only by its own mark on a route that names the project.
        if (route.Mark == false)
        {
            return Closed;
        }

        if (!route.IsRead)
        {
            return route.WriteMarked && route.ProjectSegment is not null ? null : Closed;
        }

        return route.Mark ?? route.ProjectSegment is not null ? null : Closed;
    }
}
