using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Authoring.Application.Reports;

/// <summary>What a request for a release-scoped report must satisfy before anything is queued.</summary>
/// <param name="permissions">The permission evaluator of the pipeline.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="releases">The releases of the Orchestrator module.</param>
internal sealed class ReleaseReportGate(
    IPermissionEvaluator permissions,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IReleaseComponentSetReader releases)
{
    /// <summary>The refusal, or null when the report can be queued.</summary>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="request">The validated request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task<Error?> RefusalAsync(Guid projectId, ReportRequest request, CancellationToken cancellationToken)
    {
        // The report carries the release's decision, so the right the decision route asks for is needed too. It is
        // checked before the release is looked up: without it the answer says nothing about which releases exist.
        var context = tenant.Require();
        var granted = principals.Current is { } principal
            ? await permissions.EvaluateAsync(Permissions.Decision.Read, principal, context, cancellationToken).ConfigureAwait(false)
            : PermissionDecision.Denied(ApiErrorCode.Forbidden);
        if (!granted.IsGranted)
        {
            return granted.ToError();
        }

        if (request.SelectedIds.Count != 1)
        {
            return AuthoringErrors.Invalid("/selected_ids", "out_of_range", "a release report names exactly one release");
        }

        var release = await releases.FindAsync(request.SelectedIds[0], projectId, cancellationToken).ConfigureAwait(false);

        return release switch
        {
            null => AuthoringErrors.Invalid("/selected_ids", "unknown_selection", "the selected id is not a release of this project"),
            { Active: false } => AuthoringErrors.Invalid("/selected_ids", "release_not_active", "the selected release is not active yet"),
            _ => null,
        };
    }
}
