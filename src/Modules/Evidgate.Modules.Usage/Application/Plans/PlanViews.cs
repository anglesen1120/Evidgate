using Evidgate.Modules.Usage.Domain;

namespace Evidgate.Modules.Usage.Application.Plans;

/// <summary>One limit of a plan revision.</summary>
internal sealed record PlanLimitView(string Metric, string Unit, string Period, long Limit)
{
    /// <summary>The two limits every revision states.</summary>
    internal static IReadOnlyList<PlanLimitView> Of(long results, long aiCreditMicro) =>
    [
        new(PlanMetrics.Results, PlanMetrics.ResultsUnit, PlanMetrics.Month, results),
        new(PlanMetrics.AiCredit, PlanMetrics.AiCreditUnit, PlanMetrics.Month, aiCreditMicro),
    ];
}

/// <summary>One published revision; <paramref name="Id"/> is what an assignment and <c>If-Match</c> name.</summary>
internal sealed record PlanRevisionView(
    Guid Id,
    string Code,
    long Revision,
    string Label,
    IReadOnlyList<PlanLimitView> Limits,
    Guid PublishedBy,
    DateTimeOffset PublishedAt);

/// <summary>A page of plans or of one plan's revisions.</summary>
internal sealed record PlanRevisionPage(IReadOnlyList<PlanRevisionView> Items, string? NextCursor);

/// <summary>
/// A committed assignment; <paramref name="Id"/> is the next change's <c>If-Match</c> and
/// <paramref name="PreviousPlanRevisionId"/> is null for the organization's first one.
/// </summary>
internal sealed record PlanAssignmentReceipt(
    Guid Id,
    Guid PlanRevisionId,
    IReadOnlyList<PlanLimitView> Limits,
    DateTimeOffset EffectiveAt,
    Guid SupportGrantId,
    Guid? PreviousPlanRevisionId);

/// <summary>
/// One metric of the current month: the plan's ceiling, the organization's own cap, and what was used. The stricter
/// of the two limits applies; a null one does not limit.
/// </summary>
internal sealed record PlanUsageView(string Metric, string Unit, long? PlanLimit, decimal? OwnCap, decimal Used);

/// <summary>An organization's current assignment, or <c>unassigned</c> with its usage.</summary>
internal sealed record PlanAssignmentView(
    string Status,
    Guid? Id,
    Guid? PlanRevisionId,
    string? PlanCode,
    long? PlanRevision,
    string? Label,
    DateTimeOffset? EffectiveAt,
    string Period,
    IReadOnlyList<PlanUsageView> Usage);
