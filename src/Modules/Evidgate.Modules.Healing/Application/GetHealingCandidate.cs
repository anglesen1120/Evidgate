using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;

namespace Evidgate.Modules.Healing.Application;

/// <summary>One candidate (<c>GET /v1/healing/candidates/{c}</c>).</summary>
/// <param name="CandidateId">The candidate id from the route.</param>
internal sealed record GetHealingCandidateQuery(Guid CandidateId) : IQuery<Result<HealingCandidateView>>;

/// <summary>
/// Handler of <see cref="GetHealingCandidateQuery"/>: <c>healing:triage</c> reads. An unknown id and another tenant's
/// id answer 404; a visible candidate of a project outside the credential's or the request's scope is 403
/// <c>project_scope_mismatch</c>, like the list.
/// </summary>
[Permission(Permissions.Healing.Triage)]
internal sealed class GetHealingCandidateQueryHandler(
    HealingCandidateReadStore store,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<GetHealingCandidateQuery, Result<HealingCandidateView>>
{
    /// <inheritdoc />
    public async ValueTask<Result<HealingCandidateView>> Handle(
        GetHealingCandidateQuery query,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Healing, nameof(GetHealingCandidateQuery));

        // RLS answers null for an unknown or another tenant's id: that is the 404.
        var candidate = await store.GetAsync(query.CandidateId, cancellationToken).ConfigureAwait(false);
        if (candidate is null)
        {
            return Result.Failure<HealingCandidateView>(Error.NotFound("no candidate with that id is visible to this tenant"));
        }

        return HealingScopeGuard.Project(candidate.ProjectId, principals, tenant) is { } mismatch
            ? Result.Failure<HealingCandidateView>(mismatch)
            : Result.Success(candidate);
    }
}
