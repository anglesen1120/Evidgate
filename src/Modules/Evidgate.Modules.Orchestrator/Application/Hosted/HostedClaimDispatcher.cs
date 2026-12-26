using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>
/// Finds the hosted worker a job across organizations. The worker belongs to none, so each candidate is claimed
/// under the organization the database named for it, in a transaction of its own.
/// </summary>
internal sealed class HostedClaimDispatcher(
    HostedClaimCandidates candidates,
    IRequestTenantContextSetter tenants,
    IMediator mediator)
{
    internal ValueTask<Result<HostedJobClaimDto>> ClaimAsync(
        Guid workerId,
        string claimKey,
        CancellationToken cancellationToken) =>
        HostedClaimRace.RunAsync(
            token => candidates.ReadAsync(workerId, claimKey, token),
            async (candidate, token) =>
            {
                using var tenant = tenants.Publish(candidate.OrgId, projectId: null);
                return await mediator.Send(new ClaimHostedJobCommand(candidate.JobId, claimKey), token)
                    .ConfigureAwait(false);
            },
            cancellationToken);
}
