using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Contracts;
using static Evidgate.Modules.Authoring.Infrastructure.Generation.GenerationRunStore;

namespace Evidgate.Modules.Authoring.Application.Generation;

/// <summary>Reads the stored text of a result text generation for a caller who may read the facts behind it.</summary>
/// <param name="db">The tenant-scoped Dapper seam.</param>
/// <param name="permissions">The permission evaluator of the pipeline.</param>
/// <param name="principals">The caller.</param>
/// <param name="tenant">The request's tenant context.</param>
/// <param name="decisions">The stored release decisions of the Policy module.</param>
/// <param name="evidence">The stored evidence revisions of the Orchestrator module.</param>
internal sealed class ResultTextReader(
    ITenantDb db,
    IPermissionEvaluator permissions,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    IReleaseDecisionReader decisions,
    IEvidenceFreshnessReader evidence)
{
    /// <summary>
    /// The text of a succeeded result text generation. The text restates its facts, so the permission to read them is
    /// asked on every read, before the row is touched.
    /// </summary>
    /// <param name="orgId">The organization of the scope.</param>
    /// <param name="projectId">The project of the route.</param>
    /// <param name="generationId">The generation.</param>
    /// <param name="kind">Its result text kind.</param>
    /// <param name="refs">The stored input references of the run.</param>
    /// <param name="cancellationToken">The request's token.</param>
    /// <returns>A refusal, or the text; the text is null when no row is stored.</returns>
    internal async Task<(GenerationResultTextDto? Text, Error? Refusal)> ReadAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        string kind,
        InputRefs refs,
        CancellationToken cancellationToken)
    {
        if (await ResultTextPermissions
                .RefusalAsync(permissions, principals.Current, tenant.Require(), kind, cancellationToken)
                .ConfigureAwait(false) is { } refusal)
        {
            return (null, refusal);
        }

        var row = await db.QuerySingleOrDefaultAsync<AuthoringResultTextSql.Row>(
            AuthoringResultTextSql.Find,
            new { org_id = orgId, project_id = projectId, id = generationId },
            cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            return (null, null);
        }

        var newer = kind == GenerationActionSpec.ReleaseSummaryAction
            ? await NewerReleaseEvidenceAsync(projectId, refs, cancellationToken).ConfigureAwait(false)
            : await NewerRunEvidenceAsync(refs, cancellationToken).ConfigureAwait(false);
        return (ResultTextDocuments.ToDto(kind, row.Statements, row.Facts, newer), null);
    }

    // A later decision of the release, or a later frozen revision of a run the summarized decision judged.
    private async Task<bool> NewerReleaseEvidenceAsync(
        Guid projectId,
        InputRefs refs,
        CancellationToken cancellationToken)
    {
        if (refs.ReleaseId is not { } releaseId
            || await decisions.FindLatestAsync(releaseId, projectId, cancellationToken).ConfigureAwait(false)
                is not { } latest)
        {
            return false;
        }

        if (latest.Id != refs.DecisionId)
        {
            return true;
        }

        var uses = (latest.Components ?? [])
            .Where(component => component.RunId is not null)
            .Select(component => new EvidenceUse(component.RunId!.Value, component.ComponentId, component.EvidenceRevision))
            .ToList();
        return await AnyRevisionAfterAsync(releaseId, uses, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> NewerRunEvidenceAsync(InputRefs refs, CancellationToken cancellationToken) =>
        refs.RunId is { } runId
        && await AnyRevisionAfterAsync(null, [new EvidenceUse(runId, null, refs.EvidenceRevision)], cancellationToken)
            .ConfigureAwait(false);

    private async Task<bool> AnyRevisionAfterAsync(
        Guid? releaseId,
        List<EvidenceUse> uses,
        CancellationToken cancellationToken)
    {
        if (uses.Count == 0)
        {
            return false;
        }

        var facts = await evidence.ReadAsync(releaseId, uses, cancellationToken).ConfigureAwait(false);
        return facts.Any(fact => fact.NewestRevision is { } newest
            && uses.Any(use => use.RunId == fact.RunId
                && use.ComponentKey == fact.ComponentKey
                && (use.EvidenceRevision is not { } used || newest > used)));
    }
}
