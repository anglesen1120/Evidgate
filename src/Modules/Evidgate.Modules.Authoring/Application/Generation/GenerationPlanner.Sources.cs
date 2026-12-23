using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Infrastructure.Generation;

namespace Evidgate.Modules.Authoring.Application.Generation;

internal sealed partial class GenerationPlanner
{
    // A mixed source and a source the action does not read are answered before any per-action detail.
    private static Error? SourceShape(GenerationAsk ask)
    {
        if (ask.BugId is not null && ask.RequirementIds is not null)
        {
            return GenerationErrors.Invalid("/bug_id", "mixed_sources", "a run reads requirements or a bug, not both");
        }

        if (ask.RequirementIds is not null && ask.Action is not GenerationActionSpec.ChecklistAction)
        {
            return GenerationErrors.Invalid("/requirement_ids", "not_supported", "requirement_ids is not an input of this action");
        }

        if (ask.BugId is not null && ask.Action is not GenerationActionSpec.TestCaseAction)
        {
            return GenerationErrors.Invalid("/bug_id", "not_supported", "bug_id is not an input of this action");
        }

        return null;
    }

    private static Error? ValidateChecklist(GenerationAsk ask)
    {
        if (ask.RequirementIds is { } requirementIds)
        {
            if (requirementIds.Count == 0)
            {
                return GenerationErrors.Invalid("/requirement_ids", "required", "at least one requirement id is required");
            }

            if (requirementIds.Count > MaxRequirements)
            {
                return GenerationErrors.Invalid(
                    "/requirement_ids", "too_many_items", "one run covers at most 20 requirements");
            }

            if (requirementIds.Distinct().Count() != requirementIds.Count)
            {
                return GenerationErrors.Invalid("/requirement_ids", "duplicate", "a requirement is named twice");
            }
        }

        return ask.RequirementIds is null && IntakeRef(ask) is null
            ? GenerationErrors.Invalid("/intake_id", "required", "an intake id is required")
            : null;
    }

    private static Error? ValidateTestCases(GenerationAsk ask)
    {
        if (ask.BugId is not null)
        {
            return ask.ChecklistItemIds is { Count: 1 }
                ? null
                : GenerationErrors.Invalid(
                    "/checklist_item_ids", "one_item_required", "a bug run names exactly one checklist item");
        }

        return ValidateIds("/checklist_item_ids", ask.ChecklistItemIds);
    }

    // The requirement and bug reads are refused closed as not found when the caller cannot read authoring data.
    private async Task<Error?> UnreadableSourceErrorAsync(GenerationAsk ask, CancellationToken cancellationToken)
    {
        if (ask.RequirementIds is null && ask.BugId is null)
        {
            return null;
        }

        var principal = principals.Current;
        var granted = principal is not null
            && (await permissions
                .EvaluateAsync(Permissions.Authoring.Read, principal, tenant.Require(), cancellationToken)
                .ConfigureAwait(false)).IsGranted;
        if (granted)
        {
            return null;
        }

        return ask.RequirementIds is not null
            ? GenerationErrors.Invalid("/requirement_ids/0", "requirement_not_found", GenerationSourceReader.RequirementNotFoundMessage)
            : GenerationErrors.Invalid("/bug_id", "bug_not_found", GenerationSourceReader.BugNotFoundMessage);
    }

    private static Guid? IntakeRef(GenerationAsk ask) =>
        ask.IntakeId is { } id && id != Guid.Empty ? id : null;
}
