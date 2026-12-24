using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application.Testability;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Authoring.Endpoints;

/// <summary>
/// The project testability route under <c>/v1/projects/{p}/testability</c>: the newest stored measurement. The
/// permission and the tenant are the C2 pipeline's; the handler reads and never computes.
/// </summary>
internal static class AuthoringTestabilityEndpoints
{
    internal static void MapAuthoringTestabilityEndpoints(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/projects/{p}/testability", GetAsync)
            .DenyApiToken()
            .Produces<ProjectTestabilityDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status403Forbidden)
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("The project's testability score, measured when a script was registered")
            .WithDescription(
                "The number is measured when a script is registered, so a case approved after the last registration is "
                + "not in it yet. Clients render the supplied number and never compute one.");
    }

    private static async Task<Result<ProjectTestabilityDto>> GetAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        RawBodyGuard.RequireAuthenticatedTenant(context.RequestServices);

        return await mediator.Send(new GetProjectTestabilityQuery(p), cancellationToken).ConfigureAwait(false);
    }
}
