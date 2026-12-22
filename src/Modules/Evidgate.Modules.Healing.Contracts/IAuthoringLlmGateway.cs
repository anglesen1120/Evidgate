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
    ValueTask<bool> HasCreditAsync(Guid orgId, CancellationToken cancellationToken);

    /// <summary>Places one call. The caller holds no tenant scope or transaction open.</summary>
    Task<AuthoringLlmReply> InvokeAsync(Guid orgId, AuthoringLlmCall request, CancellationToken cancellationToken);
}

/// <summary>The output shapes an authoring call may ask for; a caller never supplies schema text.</summary>
public enum AuthoringOutputSchema
{
    ChecklistV1,
}

/// <summary>Why the gateway placed no answer.</summary>
public enum AuthoringLlmRefusal
{
    ProviderDisabled,
    KillSwitch,
    NotOptedIn,
    CreditExhausted,
    BudgetExceeded,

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
/// <param name="CostMicro">The credit the call consumed once settled; 0 when nothing was consumed.</param>
/// <param name="Refusal">Why nothing was answered.</param>
/// <param name="RefusalReason">The gateway's own reason code for the refusal.</param>
public sealed record AuthoringLlmReply(
    string? Status,
    string? Content,
    Guid? CallId,
    long CostMicro,
    AuthoringLlmRefusal? Refusal,
    string? RefusalReason)
{
    public override string ToString() =>
        $"AuthoringLlmReply {{ Status = {Status}, CallId = {CallId}, CostMicro = {CostMicro}, Refusal = {Refusal} }}";
}
