using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Hosted;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Identity.Endpoints;

/// <summary>
/// <c>POST /v1/hosted-workers/token</c>: Evidgate's hosted worker trades a signed assertion for a 15-minute worker
/// token. It is hardened as <see cref="AgentTokenEndpoints"/> is; every refusal is the same answer.
/// </summary>
public static class HostedWorkerTokenEndpoints
{
    /// <summary>Maps the route and returns the group (only the result filter applies: there is no tenant).</summary>
    /// <param name="routes">The route builder.</param>
    public static RouteGroupBuilder MapHostedWorkerTokenEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("identity");

        group.MapPostRuntimeBound("/hosted-workers/token", ExchangeAsync)
            .WithJsonBodyLimit()
            .Accepts<HostedWorkerTokenRequest>("application/json")
            .Produces<HostedWorkerTokenResponse>(StatusCodes.Status200OK)
            .WithSummary("Exchange a hosted worker's signed assertion for a 15-minute worker token");

        return group;
    }

    private static async Task<Result<HostedWorkerTokenResponse>> ExchangeAsync(
        HttpContext context,
        HostedTokens tokens,
        HostedWorkerTokenExchange exchange,
        ExchangeRateLimiter limiter,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!tokens.Enabled)
        {
            return Result.Failure<HostedWorkerTokenResponse>(HostedWorkerErrors.NotConfigured);
        }

        var address = ClientIp.LimiterKey(context);
        // Its own prefix, so agents and CI jobs behind the same address never spend the worker's window.
        if (await AgentTokenEndpoints.ThrottleAsync(context, limiter, "hosted-ip:" + address, cancellationToken)
            .ConfigureAwait(false) is { } busy)
        {
            return Result.Failure<HostedWorkerTokenResponse>(busy);
        }

        var assertion = await AgentTokenEndpoints.ReadAssertionAsync(context, cancellationToken).ConfigureAwait(false);
        if (AgentAssertion.Claimant(assertion) is not { } workerId)
        {
            return Result.Failure<HostedWorkerTokenResponse>(HostedWorkerErrors.Refused);
        }

        // Keyed by caller address too: the id is not secret, so a bucket on it alone would let anyone lock it out.
        if (await AgentTokenEndpoints
                .ThrottleAsync(context, limiter, $"hosted:{address}:{workerId:D}", cancellationToken)
                .ConfigureAwait(false) is { } throttled)
        {
            return Result.Failure<HostedWorkerTokenResponse>(throttled);
        }

        return await exchange.ExchangeAsync(workerId, assertion!, cancellationToken).ConfigureAwait(false);
    }
}
