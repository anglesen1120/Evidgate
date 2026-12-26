using System.Globalization;
using System.Text;

namespace Evidgate.Modules.Healing.Contracts;

/// <summary>
/// 08.5.1-T1: the closed <c>healing_llm_call.status</c> vocabulary (migration 0054's CHECK). The gateway records
/// exactly these values, so the constants and the DDL cannot drift: a value that is not here is not storable.
/// </summary>
public static class HealingLlmStatuses
{
    /// <summary>The provider answered and the declared schema accepted the answer.</summary>
    public const string Ok = "ok";

    /// <summary>The per-call time budget was exhausted (AC2).</summary>
    public const string Timeout = "timeout";

    /// <summary>The answer failed the caller-declared JSON Schema on both attempts (AC1).</summary>
    public const string SchemaViolation = "llm_schema_violation";

    /// <summary>The period budget of <c>healing_llm_budget</c> was spent, so no call was placed (AC3).</summary>
    public const string BudgetExceeded = "budget_exceeded";

    /// <summary>The provider could not answer (transport failure, non-success status, unreadable body).</summary>
    public const string Error = "error";

    /// <summary>
    /// The redaction pipeline's second pass still found a secret-shaped value, so nothing was sent. Written by the
    /// gateway only: a provider that reports it is recorded as <see cref="Error"/>.
    /// </summary>
    public const string BlockedLeak = "blocked_leak";

    /// <summary>
    /// The tenant has no active consent for this destination that covers the project, so nothing was sent. Written by
    /// the gateway only: a provider that reports it is recorded as <see cref="Error"/>.
    /// </summary>
    public const string BlockedNoOptin = "blocked_no_optin";

    /// <summary>
    /// Whether <paramref name="status"/> is one of this closed vocabulary — the only values the DDL accepts. The verdict
    /// lives next to the constants so a new status cannot be storable in SQL and rejected here, or the reverse.
    /// </summary>
    /// <param name="status">A status, as a provider or the gateway reported it.</param>
    /// <returns><see langword="true"/> when the value may be written to <c>healing_llm_call.status</c>.</returns>
    public static bool IsKnown(string? status) =>
        status is Ok or Timeout or SchemaViolation or BudgetExceeded or Error or BlockedLeak or BlockedNoOptin;
}

/// <summary>
/// 08.5.1-T1: the closed <c>healing_llm_call.purpose</c> vocabulary (migration 0054's CHECK) and the attribution rule
/// that goes with it: an <see cref="AuthoringGeneration"/> call serves a project generation and names no incident,
/// every other purpose serves an incident, and a candidate may only be named alongside its incident (AC4, AC7).
/// </summary>
public static class HealingLlmPurposes
{
    /// <summary>A project generation (13.3.1-T2): <c>project_id</c> set, <c>incident_id</c>/<c>candidate_id</c> null.</summary>
    public const string AuthoringGeneration = "authoring_generation";

    /// <summary>A triage hypothesis (08.2.2): the incident is always named, a candidate usually is not yet.</summary>
    public const string TriageHypothesis = "triage_hypothesis";

    /// <summary>A candidate generation (08.5.4): incident and candidate both named.</summary>
    public const string CandidateGeneration = "candidate_generation";
}

/// <summary>
/// 08.5.1-T1: one gateway call, as the caller hands it to <see cref="IHealingLlmProvider"/>.
/// </summary>
/// <param name="ProjectId">
/// The project the call is attributed to and costed against. Every row of <c>healing_llm_call</c> carries it (AC4).
/// </param>
/// <param name="Purpose">One of <see cref="HealingLlmPurposes"/>; it decides whether an incident is required.</param>
/// <param name="IncidentId">
/// The incident the call serves, for every purpose except <see cref="HealingLlmPurposes.AuthoringGeneration"/>.
/// </param>
/// <param name="CandidateId">
/// The candidate the call serves, when one is already named; only ever set together with
/// <paramref name="IncidentId"/>.
/// </param>
/// <param name="Model">The model the adapter is asked for; it is recorded on the row, never derived after the fact.</param>
/// <param name="PromptVersion">The prompt template version, so output lineage survives a prompt edit (08.7.2).</param>
/// <param name="Payload">
/// The prompt body as the caller built it, <em>not yet redacted</em>: the gateway masks it before any send and the
/// adapter receives the masked text. The gateway, the recorder and the adapters must never log it, and no column of
/// <c>healing_llm_call</c> can hold it (only the redaction report, which carries counts and hashes).
/// </param>
/// <param name="ResponseSchema">
/// The JSON Schema the answer must satisfy, or null when the caller accepts any JSON answer. It is validated by the
/// gateway before the answer is returned; a schema that does not compile is refused before any provider call.
/// </param>
public sealed record HealingLlmRequest(
    Guid ProjectId,
    string Purpose,
    Guid? IncidentId,
    Guid? CandidateId,
    string Model,
    string PromptVersion,
    string Payload,
    string? ResponseSchema)
{
    /// <summary>
    /// The platform's instructions, sent apart from <see cref="Payload"/> where the provider has a system part. It can
    /// carry tenant role text, so it is masked like the payload.
    /// </summary>
    public string? SystemPrompt { get; init; }

    /// <summary>
    /// The record's textual form without the two members that carry text (AC6). A request can reach a log line, an
    /// exception message or a debugger through <see cref="object.ToString"/> alone, so the prompt body and the declared
    /// schema are reported as their lengths and never as their content. <see cref="object.ToString"/> is built from this
    /// method, so overriding it here redacts every form the record prints in.
    /// </summary>
    /// <param name="builder">The builder the record's text is written into.</param>
    /// <returns><see langword="true"/>, because this method always writes members.</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("ProjectId = ").Append(ProjectId);
        builder.Append(", Purpose = ").Append(Purpose);
        builder.Append(", IncidentId = ").Append(IncidentId);
        builder.Append(", CandidateId = ").Append(CandidateId);
        builder.Append(", Model = ").Append(Model);
        builder.Append(", PromptVersion = ").Append(PromptVersion);
        builder.Append(", SystemPrompt = ").Append(Describe(SystemPrompt));
        builder.Append(", Payload = ").Append(Describe(Payload));
        builder.Append(", ResponseSchema = ").Append(Describe(ResponseSchema));
        return true;
    }

    /// <summary>The length of a text member, or <c>null</c>, so the member's own text never leaves the request.</summary>
    /// <param name="text">The member's value.</param>
    private static string Describe(string? text) =>
        text is null ? "null" : string.Concat(text.Length.ToString(CultureInfo.InvariantCulture), " chars");
}

/// <summary>Token counts as the provider reported them; the four parts do not overlap.</summary>
public sealed record HealingLlmUsage(long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens);

/// <summary>
/// One provider answer, before the gateway's schema verdict.
/// </summary>
/// <param name="Status">One of <see cref="HealingLlmStatuses"/>.</param>
/// <param name="Content">The answer body when <paramref name="Status"/> is <see cref="HealingLlmStatuses.Ok"/>.</param>
/// <param name="Tokens">All tokens this attempt is billed for.</param>
/// <param name="Cost">Cost of this attempt in US dollars.</param>
public sealed record HealingLlmResult(string Status, string? Content, int Tokens, decimal Cost)
{
    /// <summary>What the provider reported, or null when it reported nothing.</summary>
    public HealingLlmUsage? Usage { get; init; }

    /// <summary>The provider refused before doing any work, so a cost of zero is a fact and not a missing report.</summary>
    public bool Unbilled { get; init; }

    /// <summary>Asking again would be answered the same way, so no repair attempt follows.</summary>
    public bool Final { get; init; }

    /// <summary>The provider refused the key or the account has no credit: an operator has to act.</summary>
    public bool ProviderAccount { get; init; }

    /// <summary>The provider's own reason for ending the answer, kept for the operator's log.</summary>
    public string? StopReason { get; init; }
}

/// <summary>
/// 08.5.1-T1: the provider adapter seam (00 §5.5). The gateway owns schema validation, retry, recording and fail-closed
/// behaviour; an adapter owns transport and provider-specific mapping only, and must never log or persist the payload.
/// </summary>
/// <remarks>
/// Redaction seam: the gateway masks <see cref="HealingLlmRequest.Payload"/> (raw prompt text from the caller) once per
/// call, before the budget hold is sized, and hands the adapter a request carrying the masked text; a payload
/// that still holds a secret-shaped value is not sent at all. No adapter ever sees the raw prompt, so none needs to
/// redact. The gateway also checks the tenant's active consent for the destination before the reserve and again right
/// before each send, so an adapter is never reached without one and needs no check of its own.
/// </remarks>
public interface IHealingLlmProvider
{
    /// <summary>Invokes the provider once for <paramref name="request"/>.</summary>
    /// <param name="request">The call, with a payload the gateway has already masked.</param>
    /// <param name="cancellationToken">Cancellation of the call.</param>
    /// <returns>
    /// The answer, or one of the failure statuses — an adapter maps its own transport failure, time budget and non-success
    /// status into <see cref="HealingLlmStatuses"/> instead of throwing them, so every attempt can be recorded.
    /// </returns>
    Task<HealingLlmResult> InvokeAsync(HealingLlmRequest request, CancellationToken cancellationToken);
}

/// <summary>What one admitted send carries beside the request; no caller of the gateway chooses any of it.</summary>
/// <param name="Credential">The key the call was admitted with; null to use the deployment's configured secret.</param>
/// <param name="MaxOutputTokens">The output ceiling of this send in place of the adapter's own; null keeps it.</param>
public sealed record HealingProviderCall(HealingProviderCredential? Credential, int? MaxOutputTokens)
{
    /// <summary>An opaque value that is the same for every attempt of one call; never names a tenant or a user.</summary>
    public string? SessionId { get; init; }

    /// <summary>When the whole exchange must be over.</summary>
    public DateTimeOffset? Deadline { get; init; }
}

/// <summary>An adapter that can present the admitted key to the provider.</summary>
public interface IHealingAdmittedProvider : IHealingLlmProvider
{
    /// <summary>Invokes the provider once with what <paramref name="admitted"/> carries.</summary>
    /// <param name="request">The call, with a payload the gateway has already masked.</param>
    /// <param name="admitted">The admitted key and output ceiling.</param>
    /// <param name="cancellationToken">Cancellation of the call.</param>
    Task<HealingLlmResult> InvokeAsync(
        HealingLlmRequest request, HealingProviderCall admitted, CancellationToken cancellationToken);
}
