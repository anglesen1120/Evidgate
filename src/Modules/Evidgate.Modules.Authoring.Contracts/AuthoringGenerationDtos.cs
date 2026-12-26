using System.Text.Json;
using System.Text.Json.Serialization;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>The role profile a generation request names: a custom profile version or a seed template.</summary>
/// <param name="ProfileId">The custom profile id, or the seed template id.</param>
/// <param name="VersionNo">The requested version; absent asks for the current one.</param>
/// <param name="Source"><c>custom</c> or <c>seed</c>; it must match what the id resolves to.</param>
public sealed record GenerationRoleProfileRef(Guid ProfileId, int? VersionNo, string Source);

/// <summary>
/// The body of <c>POST …/authoring/generations</c> and of its estimate. Each action refuses the members it does
/// not read with reason <c>not_supported</c>.
/// </summary>
/// <param name="Action">One of <c>checklist</c>, <c>test_case</c>, <c>rebuild</c>, <c>translate</c>.</param>
/// <param name="IntakeId">The ready intake the checklist is generated from.</param>
/// <param name="ChecklistItemIds">The items of a <c>test_case</c> request, or the item targets of a <c>rebuild</c> or <c>translate</c>.</param>
/// <param name="ManualCaseIds">The case targets of a <c>rebuild</c> or <c>translate</c>.</param>
/// <param name="FeatureNodeId">An optional target node that must equal the intake's own.</param>
/// <param name="TargetLanguage">The language a <c>translate</c> writes in; it must be enabled in the AI settings.</param>
/// <param name="RoleProfileRef">The profile to run under; required, with no client-supplied hash.</param>
/// <param name="RunNote">A caller note; refused on this route with reason <c>not_supported</c>.</param>
/// <param name="ConfirmEdited">A <c>rebuild</c> may replace a draft a person edited.</param>
public sealed record CreateGenerationRequest(
    string? Action,
    Guid? IntakeId,
    IReadOnlyList<Guid>? ChecklistItemIds,
    IReadOnlyList<Guid>? ManualCaseIds,
    Guid? FeatureNodeId,
    string? TargetLanguage,
    GenerationRoleProfileRef? RoleProfileRef,
    string? RunNote,
    bool? ConfirmEdited = null);

/// <summary>One row of the generation history: identity, state and cost only, never text.</summary>
/// <param name="GenerationId">The generation id.</param>
/// <param name="Action">The requested action.</param>
/// <param name="State">One of <c>queued</c>, <c>running</c>, <c>succeeded</c>, <c>failed</c>, <c>blocked</c>, <c>canceled</c>.</param>
/// <param name="OutcomeCode">The closed outcome code of a finished run, or null while it is live.</param>
/// <param name="ModelTier"><c>small</c> or <c>large</c>.</param>
/// <param name="CostMicro">The settled cost in micro-credits, or null while unknown.</param>
/// <param name="CacheHit">Whether the run was answered from the cache.</param>
/// <param name="CreatedAt">When the row was queued.</param>
public sealed record GenerationSummaryDto(
    Guid GenerationId,
    string Action,
    string State,
    string? OutcomeCode,
    string ModelTier,
    long? CostMicro,
    bool CacheHit,
    DateTimeOffset CreatedAt);

/// <summary>A keyset page of the generation history, newest first.</summary>
/// <param name="Items">The page.</param>
/// <param name="NextCursor">The opaque cursor of the next page, or null on the last one.</param>
public sealed record GenerationListResponse(IReadOnlyList<GenerationSummaryDto> Items, string? NextCursor);

/// <summary>The closed progress of a live run: a stage and, while it waits, an eta class.</summary>
/// <param name="Stage">One of <c>queued</c>, <c>generate</c>, <c>validate</c>.</param>
/// <param name="EtaClass"><c>short</c> or <c>long</c> while the run is live; absent once it is settled.</param>
public sealed record GenerationProgressDto(string Stage, string? EtaClass);

/// <summary>The internal failure of a finished run.</summary>
/// <param name="Code">The internal preflight or gateway code, or null.</param>
/// <param name="Retryable">Whether the recorded error says a retry may succeed.</param>
/// <param name="Stage">The stage the run reached when it failed.</param>
public sealed record GenerationErrorDto(string? Code, bool Retryable, string? Stage);

/// <summary>
/// One generation with its provenance, progress and draft references. The only model text it carries is the checked
/// result text of a succeeded release summary or failure triage.
/// </summary>
public sealed record GenerationDetailDto(
    Guid GenerationId,
    int Version,
    string Action,
    string State,
    string? OutcomeCode,
    GenerationProgressDto Progress,
    bool CacheHit,
    long? CostMicro,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    Guid? AiRunId,
    JsonElement AiSettingsRef,
    JsonElement RoleProfileRef,
    string PromptVersion,
    string OutputSchemaVersion,
    string Model,
    string ModelTier,
    string InputHash,
    IReadOnlyList<JsonElement> OutputRefs,
    IReadOnlyList<JsonElement> AcceptedRefs,
    GenerationErrorDto? Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<GenerationRequirementPinDto>? Requirements = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    Guid? BugId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    GenerationResultTextDto? ResultText = null);

/// <summary>One requirement version a generation pinned, in the label the answer names.</summary>
/// <param name="Label">The label the model was given, from <c>R1</c>.</param>
/// <param name="RequirementId">The requirement.</param>
/// <param name="VersionId">The pinned version of the requirement.</param>
/// <param name="VersionNo">The number of that version.</param>
public sealed record GenerationRequirementPinDto(string Label, Guid RequirementId, Guid VersionId, int VersionNo);

/// <summary>The answer of <c>POST …/authoring/generations/{g}/cancel</c>.</summary>
/// <param name="State">The row's state after the call.</param>
/// <param name="Changed">True when this call moved the row to <c>canceled</c>.</param>
public sealed record CancelGenerationResponse(string State, bool Changed);
