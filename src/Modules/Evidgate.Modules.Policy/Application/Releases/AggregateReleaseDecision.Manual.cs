using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Domain;

namespace Evidgate.Modules.Policy.Application.Releases;

internal sealed partial class AggregateReleaseDecisionCommandHandler
{
    private async ValueTask<Guid?> AggregateManualAsync(
        ReleaseAggregationInputs inputs,
        ReleaseEvidencePolicy policy,
        Guid orgId,
        CancellationToken cancellationToken)
    {
        var release = await components.FindAsync(inputs.ReleaseId, inputs.ProjectId, cancellationToken).ConfigureAwait(false);
        if (release is null || !release.Active)
        {
            return null;
        }

        var manual = await EvaluateManualAsync(inputs.ReleaseId, inputs.ProjectId, release, policy, cancellationToken).ConfigureAwait(false);
        var aggregate = policy.Mode == ReleaseEvidenceModes.Both
            ? ManualEvidenceRules.Combine(
                await AggregateAutomatedAsync(inputs, orgId, cancellationToken).ConfigureAwait(false),
                manual)
            : new ReleaseAggregate(policy.Id, [], manual.Completeness, manual.Decision, manual.Reasons);

        return await StoreAsync(inputs.ReleaseId, orgId, policy.Id, aggregate, manual.Inputs, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<ManualAggregate> EvaluateManualAsync(
        Guid releaseId,
        Guid projectId,
        ReleaseComponents release,
        ReleaseEvidencePolicy policy,
        CancellationToken cancellationToken)
    {
        var read = await manualEvidence.ReadBoundAsync(
            projectId,
            releaseId,
            ManualEvidenceRules.MaxRevisions,
            cancellationToken).ConfigureAwait(false);
        if (read.Exceeded)
        {
            return ManualEvidenceRules.Exceeded(policy.SelectorHash);
        }

        var required = policy.Selector is { } selector
            ? await manualEvidence.ResolveRequiredAsync(
                projectId,
                selector,
                ManualEvidenceRules.MaxRequiredCases,
                cancellationToken).ConfigureAwait(false)
            : null;
        return ManualEvidenceRules.Evaluate(
            ReleaseComponentSet.Hash(release.Components),
            read.Revisions,
            required,
            policy.SelectorHash);
    }
}
