using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>
/// What a caller must hold to read the stored facts behind a result text: asked before any fact is read, and again
/// before a stored text is served, since the text restates those facts.
/// </summary>
internal static class ResultTextPermissions
{
    /// <summary>The refusal, or null when the caller may read the facts of <paramref name="outputKind"/>.</summary>
    /// <param name="permissions">The evaluator.</param>
    /// <param name="principal">The caller; null is refused.</param>
    /// <param name="context">The request's tenant context.</param>
    /// <param name="outputKind">A result text kind.</param>
    /// <param name="cancellationToken">The request's token.</param>
    internal static async ValueTask<Error?> RefusalAsync(
        IPermissionEvaluator permissions,
        IRequestPrincipal? principal,
        IRequestTenantContext context,
        string outputKind,
        CancellationToken cancellationToken)
    {
        // A release summary reads the decision and the runs behind it; a triage reads one run.
        string[] required = outputKind == GenerationActionSpec.ReleaseSummaryAction
            ? [Permissions.Decision.Read, Permissions.Run.Read]
            : [Permissions.Run.Read];

        foreach (var permission in required)
        {
            var decision = principal is null
                ? PermissionDecision.Denied(ApiErrorCode.Forbidden)
                : await permissions.EvaluateAsync(permission, principal, context, cancellationToken)
                    .ConfigureAwait(false);
            if (!decision.IsGranted)
            {
                return decision.ToError();
            }
        }

        return null;
    }
}
