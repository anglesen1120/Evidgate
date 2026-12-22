using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Healing.Endpoints;

/// <summary>
/// The tenant's AI credit read. The delegate only binds the route parameter; authorization is the handler's
/// <c>[Permission]</c> (<c>usage:read</c>) and the error envelope is the host's.
/// </summary>
internal static class AiCreditEndpoints
{
    /// <summary>Maps the credit read on the healing <c>/v1</c> group.</summary>
    /// <param name="group">The healing group.</param>
    internal static void MapAiCreditEndpoints(this RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/orgs/{o}/ai-credit", GetAsync)
            .Produces<AiCreditView>(StatusCodes.Status200OK)
            .WithSummary("The org's AI credit balance, monthly ceiling and this month's use per project");
    }

    private static async Task<Result<AiCreditView>> GetAsync(
        Guid o,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.Send(new GetAiCreditQuery(o), cancellationToken).ConfigureAwait(false);
}
