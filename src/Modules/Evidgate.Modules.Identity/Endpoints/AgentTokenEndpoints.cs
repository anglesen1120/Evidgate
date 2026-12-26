using System.Text.Json;
using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Serialization;
using Evidgate.Modules.Identity.Agents;
using Evidgate.Modules.Identity.Application.Commands;
using Evidgate.Modules.Identity.Ci;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Evidgate.Modules.Identity.Endpoints;

/// <summary>
/// <c>POST /v1/agents/token</c>: an agent trades a signed assertion for a 15-minute token. It runs before any
/// tenant exists, so the route throttles first, resolves the claimed identity to its organization and leaves every
/// proof to the handler. Each refusal made without the key is the same answer, whatever was wrong.
/// </summary>
public static class AgentTokenEndpoints
{
    private const int MaxBodyBytes = 4096;

    /// <summary>Maps the route and returns the group (only the result filter applies: there is no tenant yet).</summary>
    /// <param name="routes">The route builder.</param>
    public static RouteGroupBuilder MapAgentTokenEndpoints(this IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);

        var group = routes.MapGroup("/v1").WithTags("identity");

        group.MapPostRuntimeBound("/agents/token", ExchangeAsync)
            .WithJsonBodyLimit()
            .Accepts<AgentTokenRequest>("application/json")
            .Produces<AgentTokenResponse>(StatusCodes.Status200OK)
            .WithSummary("Exchange an agent's signed assertion for a 15-minute agent token");

        return group;
    }

    private static async Task<Result<AgentTokenResponse>> ExchangeAsync(
        HttpContext context,
        IMediator mediator,
        AgentTokens tokens,
        ServiceIdentityStore store,
        ExchangeRateLimiter limiter,
        IRequestTenantContextSetter tenantSetter,
        IRequestPrincipalSetter principalSetter,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!tokens.Enabled)
        {
            return Result.Failure<AgentTokenResponse>(AgentErrors.NotConfigured);
        }

        var address = ClientIp.LimiterKey(context);
        // Its own prefix: agents and CI jobs behind one address must not spend each other's window.
        if (await ThrottleAsync(context, limiter, "agent-ip:" + address, cancellationToken).ConfigureAwait(false) is { } busy)
        {
            return Result.Failure<AgentTokenResponse>(busy);
        }

        var assertion = await ReadAssertionAsync(context, cancellationToken).ConfigureAwait(false);
        if (AgentAssertion.Claimant(assertion) is not { } identityId)
        {
            return Result.Failure<AgentTokenResponse>(AgentErrors.Refused);
        }

        // Keyed by caller address too: the id is not secret, so a bucket on it alone would let anyone lock the agent out.
        if (await ThrottleAsync(context, limiter, $"agent:{address}:{identityId:D}", cancellationToken).ConfigureAwait(false)
            is { } throttled)
        {
            return Result.Failure<AgentTokenResponse>(throttled);
        }

        if (await store.ResolveAsync(identityId, cancellationToken).ConfigureAwait(false) is not { } identity)
        {
            return Result.Failure<AgentTokenResponse>(AgentErrors.Refused);
        }

        using var tenant = tenantSetter.Publish(identity.OrgId, projectId: null);
        using var principal = principalSetter.Publish(RequestPrincipal.Agent(identityId, identity.PoolId, []));

        return await mediator.Send(new MintAgentTokenCommand(identityId, assertion!), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>The <c>assertion</c> of a bounded JSON object, or null for any other body.</summary>
    internal static async ValueTask<string?> ReadAssertionAsync(HttpContext context, CancellationToken cancellationToken)
    {
        var (body, _) = await BoundedJsonBody
            .ReadAsync(context, MaxBodyBytes, cancellationToken)
            .ConfigureAwait(false);

        using (body)
        {
            // A JWT is ASCII: a JSON string that is not even text (a lone surrogate) is refused before GetString.
            return body?.RootElement is { ValueKind: JsonValueKind.Object } root
                && !UnstorableJsonText.HasUnstorableText(root)
                && root.TryGetProperty("assertion", out var value)
                && value.ValueKind is JsonValueKind.String
                    ? value.GetString()
                    : null;
        }
    }

    internal static ValueTask<Error?> ThrottleAsync(
        HttpContext context, ExchangeRateLimiter limiter, string key, CancellationToken cancellationToken) =>
        RateLimitGate.AcquireAsync(
            context, limiter, RateSurface.CiExchange, key, cost: 1, "too many token exchanges; retry later", cancellationToken);
}
