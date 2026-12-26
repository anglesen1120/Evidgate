namespace Evidgate.Modules.Healing.Contracts;

/// <summary>
/// The one way another module reaches the LLM gateway for authoring work: the same redaction, opt-in, kill-switch,
/// budget and credit path as every other call, with the response schema chosen from a closed server-side list.
/// </summary>
public interface IAuthoringLlmGateway
{
    /// <summary>
    /// Null when a call for the project could be placed now: a selected provider, a kill switch that allows it and an
    /// active opt-in. Writes nothing. Run inside the caller's tenant scope.
    /// </summary>
    ValueTask<AuthoringLlmRefusal?> CheckAccessAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>True when the organization can cover what one call reserves. Run inside the caller's tenant scope.</summary>
    /// <param name="orgId">The organization.</param>
    /// <param name="model">The routed model, or null before one is routed.</param>
    /// <param name="inputChars">The characters of the instructions and data the call would carry.</param>
    /// <param name="maxOutputTokens">The output ceiling the call would ask for.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<bool> HasCreditAsync(
        Guid orgId, string? model, long inputChars, int maxOutputTokens, CancellationToken cancellationToken);

    /// <summary>
    /// The credit a new hold could take now: the balance, narrowed by what the period ceiling still leaves. Null
    /// when the organization has no credit account. Run inside the caller's tenant scope.
    /// </summary>
    ValueTask<long?> AvailableCreditMicroAsync(Guid orgId, CancellationToken cancellationToken);

    /// <summary>
    /// True when a consent request covering the project waits for its second administrator. Run inside the
    /// caller's tenant scope.
    /// </summary>
    ValueTask<bool> HasPendingOptInAsync(Guid projectId, CancellationToken cancellationToken);

    /// <summary>
    /// The credit one call of <paramref name="model"/> holds before it is sent: the most that call can cost the
    /// organization. A model the catalog does not price is quoted at the default; admission then refuses it.
    /// </summary>
    /// <param name="model">The routed model, or null before one is routed.</param>
    /// <param name="inputChars">The characters of the instructions and data the call would carry.</param>
    /// <param name="maxOutputTokens">The output ceiling the call would ask for.</param>
    long CallReserveMicro(string? model, long inputChars, int maxOutputTokens);

    /// <summary>
    /// What is on file for one call id of the organization: the only source of a call's cost. Run inside the caller's
    /// tenant scope.
    /// </summary>
    Task<AuthoringLlmCallRecord> FindCallAsync(Guid orgId, Guid callId, CancellationToken cancellationToken);

    /// <summary>
    /// True when the egress redaction would change this text, so a model would never see it as written. Pure; a
    /// caller that needs a value back unchanged refuses before it pays for a call.
    /// </summary>
    bool WouldMask(string text);

    /// <summary>
    /// The redaction of <paramref name="text"/> as the egress boundary masks it, and whether the residual pass refused
    /// the payload. Pure; a blocked payload carries an empty text.
    /// </summary>
    AuthoringRedaction Redact(string text);

    /// <summary>The rule-set version the redaction reports and hashes under.</summary>
    string RedactionVersion { get; }

    /// <summary>Places one call. The caller holds no tenant scope or transaction open.</summary>
    Task<AuthoringLlmReply> InvokeAsync(Guid orgId, AuthoringLlmCall request, CancellationToken cancellationToken);
}

/// <summary>The masked text and whether the residual pass refused the payload.</summary>
/// <param name="Text">The masked text; empty when blocked, so a caller that forgets to check cannot send the original.</param>
/// <param name="Blocked">Whether the residual pass refused the payload.</param>
public sealed record AuthoringRedaction(string Text, bool Blocked)
{
    public override string ToString() => $"AuthoringRedaction {{ Text = {Text.Length} chars, Blocked = {Blocked} }}";
}

/// <summary>The output shapes an authoring call may ask for; a caller never supplies schema text.</summary>
public enum AuthoringOutputSchema
{
    ChecklistV1,
    TestCasesV1,
    ChecklistTranslationV1,
    TestCasesTranslationV1,
    ReleaseSummaryV1,
    FailureTriageV1,
}

/// <summary>Why the gateway placed no answer.</summary>
public enum AuthoringLlmRefusal
{
    ProviderDisabled,
    KillSwitch,
    NotOptedIn,
    CreditExhausted,
    BudgetExceeded,

    /// <summary>The platform's daily AI spend ceiling has no room.</summary>
    SpendCapReached,

    /// <summary>The provider key is missing or unreadable.</summary>
    ProviderKeyUnavailable,

    /// <summary>The model the call was made for is no longer in the installed catalog.</summary>
    ModelNotSupported,

    /// <summary>A refusal this seam has no member for; <see cref="AuthoringLlmReply.RefusalReason"/> names it.</summary>
    Other,
}

/// <summary>Bounds of the inputs of one call, sized so the escaped envelope always fits the gateway's body limit.</summary>
public static class AuthoringLlmLimits
{
    public const int MaxInputs = 64;

    /// <summary>One input may use all of it: a caller never cuts a text, so redaction sees every value whole.</summary>
    public const int MaxTotalChars = 200_000;
}

/// <summary>One block of untrusted text; it reaches the model only as delimited data.</summary>
public sealed record AuthoringLlmInput(string SourceId, string Text)
{
    public override string ToString() => $"AuthoringLlmInput {{ SourceId = {SourceId}, Text = {Text.Length} chars }}";
}

/// <summary>One authoring call. <see cref="Instructions"/> is server-authored text, never tenant content.</summary>
public sealed record AuthoringLlmCall(
    Guid ProjectId,
    string Model,
    string PromptVersion,
    string Instructions,
    IReadOnlyList<AuthoringLlmInput> Inputs,
    AuthoringOutputSchema Schema)
{
    /// <summary>
    /// The id the call's credit is held under and its reporting row takes, chosen by a caller that must find the call
    /// again after a fault. It names one invocation only; null lets the gateway choose.
    /// </summary>
    public Guid? CallId { get; init; }

    /// <summary>
    /// A pure check of the raw answer the caller runs its own structure rules in: false means the caller cannot use
    /// it. The gateway runs it after its schema check and before settling, so a false answer is a schema violation
    /// (the tenant pays nothing, the call is retried once). It must not throw or touch state.
    /// </summary>
    public Func<string, bool>? Accepts { get; init; }

    /// <summary>
    /// Told each answer the schema or <see cref="Accepts"/> refused, which the reply then drops. Observes only: it
    /// cannot change the outcome, and what it throws is ignored.
    /// </summary>
    public Action<string>? OnRefused { get; init; }

    /// <summary>
    /// The most output tokens one attempt may produce, sized by the caller for what it asks; the gateway holds and
    /// sends this same number. Null keeps the adapter's own ceiling.
    /// </summary>
    public int? MaxOutputTokens { get; init; }

    public override string ToString() =>
        $"AuthoringLlmCall {{ ProjectId = {ProjectId}, Model = {Model}, Inputs = {Inputs.Count} }}";
}

/// <summary>
/// The answer. A placed call carries a <see cref="Status"/> (a <see cref="HealingLlmStatuses"/> value) and its call id;
/// a refusal carries <see cref="Refusal"/> and no status.
/// </summary>
/// <param name="Status">The terminal status of the last attempt, or null on a refusal.</param>
/// <param name="Content">The schema-valid output of an <c>ok</c> call.</param>
/// <param name="CallId">The call row of the last attempt, or null when none is known.</param>
/// <param name="Refusal">Why nothing was answered.</param>
/// <param name="RefusalReason">The gateway's own reason code for the refusal.</param>
public sealed record AuthoringLlmReply(
    string? Status,
    string? Content,
    Guid? CallId,
    AuthoringLlmRefusal? Refusal,
    string? RefusalReason)
{
    public override string ToString() =>
        $"AuthoringLlmReply {{ Status = {Status}, CallId = {CallId}, Refusal = {Refusal} }}";
}

/// <summary>One call id as the ledger and the call table hold it.</summary>
/// <param name="Pending">
/// True while the call's credit hold is open or a send under it is not yet recorded: the figures below are not final.
/// </param>
/// <param name="Exists">True when the call row under this id exists.</param>
/// <param name="ConsumedMicro">The credit the organization paid for the call.</param>
public sealed record AuthoringLlmCallRecord(bool Pending, bool Exists, long ConsumedMicro);
