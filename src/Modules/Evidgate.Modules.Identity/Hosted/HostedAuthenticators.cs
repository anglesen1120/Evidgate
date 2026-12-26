using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.Modules.Identity.Authorization;
using Evidgate.Modules.Identity.Tokens;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Identity.Hosted;

/// <summary>
/// The worker's own token: no organization, and only the claim. The worker's row is read on every request, so a
/// revocation or an expiry binds the next one, and a refused token never yields a caller.
/// </summary>
internal sealed class HostedWorkerAuthenticator(
    IHttpContextAccessor accessor,
    HostedTokens tokens,
    HostedWorkerStore store)
    : BearerTokenAuthenticator(accessor)
{
    protected override async ValueTask<BearerVerdict?> JudgeAsync(
        string token, Endpoint? endpoint, CancellationToken cancellationToken)
    {
        if (await tokens.ReadWorkerAsync(token).ConfigureAwait(false) is not { } workerId)
        {
            return null;
        }

        if (await store.ResolveAsync(workerId, cancellationToken).ConfigureAwait(false) is not { Usable: true })
        {
            return new BearerVerdict(null, HostedWorkerErrors.Refused);
        }

        return endpoint?.Metadata.GetMetadata<HostedWorkerRouteMetadata>() is null
            ? new BearerVerdict(null, HostedWorkerErrors.NoRoute)
            : new BearerVerdict(
                new AuthenticatedCaller(
                    RequestPrincipal.HostedWorker(workerId, PermissionEvaluator.HostedWorkerPermissions)),
                Refusal: null);
    }
}

/// <summary>The job token: the worker, bound to the organization, project and job it claimed.</summary>
internal sealed class HostedJobAuthenticator(
    IHttpContextAccessor accessor,
    HostedTokens tokens,
    HostedWorkerStore store)
    : BearerTokenAuthenticator(accessor)
{
    protected override async ValueTask<BearerVerdict?> JudgeAsync(
        string token, Endpoint? endpoint, CancellationToken cancellationToken)
    {
        if (await tokens.ReadJobAsync(token).ConfigureAwait(false) is not { } claims)
        {
            return null;
        }

        if (await store.ResolveAsync(claims.WorkerId, cancellationToken).ConfigureAwait(false) is not { Usable: true }
            || !await store.IsOrgActiveAsync(claims.OrgId, cancellationToken).ConfigureAwait(false))
        {
            return new BearerVerdict(null, HostedWorkerErrors.Refused);
        }

        return endpoint?.Metadata.GetMetadata<HostedJobRouteMetadata>() is null
            ? new BearerVerdict(null, HostedWorkerErrors.NoRoute)
            : new BearerVerdict(
                new AuthenticatedCaller(
                    RequestPrincipal.ForHostedJob(
                        claims.WorkerId, claims.Binding, PermissionEvaluator.HostedJobPermissions),
                    claims.OrgId,
                    claims.Binding.ProjectId),
                Refusal: null);
    }
}
