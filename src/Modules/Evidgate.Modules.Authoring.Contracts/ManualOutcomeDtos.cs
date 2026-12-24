namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>Cases per outcome; <see cref="Total"/> is the sum of the other five, and a case with no result is <c>not_executed</c>.</summary>
/// <param name="Total">Distinct cases counted, each once however many requirements reach it.</param>
/// <param name="Passed">Cases whose latest result is <c>passed</c>.</param>
/// <param name="Failed">Cases whose latest result is <c>failed</c>.</param>
/// <param name="Blocked">Cases whose latest result is <c>blocked</c>.</param>
/// <param name="Skipped">Cases whose latest result is <c>skipped</c>.</param>
/// <param name="NotExecuted">Cases with no result; never read as passed or skipped.</param>
public sealed record ManualOutcomeCountsDto(
    int Total,
    int Passed,
    int Failed,
    int Blocked,
    int Skipped,
    int NotExecuted);

/// <summary>Outcome counts of the cases whose current checklist item sits on one feature node.</summary>
/// <param name="FeatureNodeId">The feature node.</param>
/// <param name="Title">Its title.</param>
/// <param name="Counts">The counts of the cases on it.</param>
public sealed record ManualOutcomeFeatureDto(
    Guid FeatureNodeId,
    string Title,
    ManualOutcomeCountsDto Counts);

/// <summary>Outcome counts of the cases one live requirement reaches.</summary>
/// <param name="RequirementId">The requirement.</param>
/// <param name="Title">Its title.</param>
/// <param name="ExternalRef">Its external reference, when it has one.</param>
/// <param name="Counts">The counts of the cases it reaches.</param>
public sealed record ManualOutcomeRequirementDto(
    Guid RequirementId,
    string Title,
    string? ExternalRef,
    ManualOutcomeCountsDto Counts);

/// <summary>The 200 body of <c>getManualRunSummary</c>: the outcome of one manual run, open or closed.</summary>
/// <param name="ManualRunId">The run.</param>
/// <param name="State"><c>open</c> or <c>closed</c>.</param>
/// <param name="Counts">The counts over every pinned case, each once.</param>
/// <param name="Features">One row per feature node holding at least one pinned case.</param>
/// <param name="Requirements">One row per live requirement reached by at least one pinned case.</param>
public sealed record ManualRunOutcomeSummaryDto(
    Guid ManualRunId,
    string State,
    ManualOutcomeCountsDto Counts,
    IReadOnlyList<ManualOutcomeFeatureDto> Features,
    IReadOnlyList<ManualOutcomeRequirementDto> Requirements);
