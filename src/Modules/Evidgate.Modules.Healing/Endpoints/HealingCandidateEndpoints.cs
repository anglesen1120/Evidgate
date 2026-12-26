using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Application;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Healing.Endpoints;

/// <summary>
/// The candidate reads: the delegates only bind 00 §9.1's query parameters; authorization is the pipeline
/// (<c>healing:triage</c>) and the 00 §9.2 envelope is the host's <c>ResultEndpointFilter</c>. Both are for a user
/// session only, so both are closed to project API tokens.
/// </summary>
internal static class HealingCandidateEndpoints
{
    /// <summary>Maps both reads on the healing <c>/v1</c> group.</summary>
    internal static void MapHealingCandidateEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/projects/{p}/healing/candidates", ListCandidatesAsync)
            .DenyApiToken()
            .Produces<HealingCandidatePage>(StatusCodes.Status200OK)
            .WithSummary("Cursor list of a project's healing candidates, newest first (08.3.1)");

        group.MapGet("/healing/candidates/{c}", GetCandidateAsync)
            .DenyApiToken()
            .Produces<HealingCandidate>(StatusCodes.Status200OK)
            .WithSummary("Read one healing candidate (08.3.1)");
    }

    /// <summary>
    /// A repeated <c>state</c> or <c>cursor</c>, or a blank <c>state</c>, is a 422 rather than a page quietly narrowed;
    /// a blank <c>cursor</c> or <c>limit</c> counts as absent. The handler validates the values.
    /// </summary>
    private static async Task<Result<HealingCandidatePage>> ListCandidatesAsync(
        Guid p,
        HttpContext context,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var query = context.Request.Query;
        if (IncidentListRules.LimitError(query["limit"], out var limit) is { } limitError)
        {
            return Result.Failure<HealingCandidatePage>(limitError);
        }

        foreach (var name in new[] { "state", "cursor" })
        {
            if (query.TryGetValue(name, out var values) && (values.Count != 1 || (name != "cursor" && string.IsNullOrEmpty(values[0]))))
            {
                return Result.Failure<HealingCandidatePage>(Error.Invalid(
                    $"{name} has an invalid value",
                    [new ErrorDetail(name, "invalid_value")]));
            }
        }

        string? Single(string name) => query.TryGetValue(name, out var values) ? values[0] : null;
        var cursor = Single("cursor");
        return await mediator
            .Send(new ListHealingCandidatesQuery(p, Single("state"), string.IsNullOrEmpty(cursor) ? null : cursor, limit), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<Result<HealingCandidate>> GetCandidateAsync(
        Guid c,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.Send(new GetHealingCandidateQuery(c), cancellationToken).ConfigureAwait(false);
}
