using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Contracts;
using Mediator;

namespace Evidgate.Modules.Policy.Application.Queries;

/// <summary>One release's stored decision as a polled read (<c>GET /v1/releases/{id}/decision</c>).</summary>
/// <param name="ReleaseId">The release from the route.</param>
internal sealed record GetReleaseDecisionQuery(Guid ReleaseId) : IQuery<Result<ReleaseDecision>>;

/// <summary>
/// Handler of <see cref="GetReleaseDecisionQuery"/>: the newest stored aggregate with what is true about its evidence
/// now, or the pending body while there is none. A pure read: it writes, enqueues and dispatches nothing. An unknown,
/// another tenant's and a sibling project's release take one 404.
/// </summary>
[Permission(Permissions.Decision.Read)]
internal sealed class GetReleaseDecisionQueryHandler(
    ReleaseDecisionReader decisions,
    ReleaseFreshness freshness,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IReleaseAggregationReader releases)
    : IQueryHandler<GetReleaseDecisionQuery, Result<ReleaseDecision>>
{
    /// <inheritdoc />
    public async ValueTask<Result<ReleaseDecision>> Handle(GetReleaseDecisionQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Policy, nameof(GetReleaseDecisionQuery));

        var projectId = await releases.GetProjectIdAsync(query.ReleaseId, cancellationToken).ConfigureAwait(false);
        if (projectId is not { } project || PolicyScope.Project(project, principals, tenant) is not null)
        {
            return Result.Failure<ReleaseDecision>(Error.NotFound("no release with that id is visible to this tenant"));
        }

        var stored = await decisions.FindLatestAsync(query.ReleaseId, cancellationToken).ConfigureAwait(false);
        return Result.Success(stored is null
            ? ReleaseDecision.Pending(query.ReleaseId)
            : await freshness.DescribeAsync(stored, cancellationToken).ConfigureAwait(false));
    }
}
