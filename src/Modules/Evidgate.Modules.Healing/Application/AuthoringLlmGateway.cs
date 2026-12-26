using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// The authoring seam: wraps server instructions and untrusted inputs as delimited data, asks the one healing gateway
/// under a closed schema set and reports the row id of the call. Preflight reads nothing and writes nothing; the
/// gateway itself enforces opt-in, kill switch and credit at send time.
/// </summary>
internal sealed class AuthoringLlmGateway(
    HealingLlmGateway gateway,
    HealingOptInStore optins,
    IHealingAvailabilityResolver availability,
    IPromptContextBuilder prompts,
    IRedactionPipeline redaction,
    ITenantDb db,
    TimeProvider clock,
    IOptions<HealingProviderOptions> options) : IAuthoringLlmGateway
{
    /// <summary>The embedded checklist response schema.</summary>
    internal const string ChecklistSchemaKey = "Evidgate.Modules.Healing.contracts.schemas.authoring-generation-checklist.v1.json";

    /// <summary>The embedded test-case response schema.</summary>
    internal const string TestCasesSchemaKey = "Evidgate.Modules.Healing.contracts.schemas.authoring-generation-test-cases.v1.json";

    private const string TranslationSuffix = "-translation.v1.json";
    private const string SchemaPrefix = "Evidgate.Modules.Healing.contracts.schemas.authoring-generation-";

    private static readonly Lazy<string> ChecklistTranslationSchema = new(
        () => ReadResource(SchemaPrefix + "checklist" + TranslationSuffix),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string> TestCasesTranslationSchema = new(
        () => ReadResource(SchemaPrefix + "test-cases" + TranslationSuffix),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string> ReleaseSummarySchema = new(
        () => ReadResource(SchemaPrefix + "release-summary.v1.json"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string> FailureTriageSchema = new(
        () => ReadResource(SchemaPrefix + "failure-triage.v1.json"),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string> ChecklistSchema = new(
        () => ReadResource(ChecklistSchemaKey),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<string> TestCasesSchema = new(
        () => ReadResource(TestCasesSchemaKey),
        LazyThreadSafetyMode.ExecutionAndPublication);

    // A quote does not know which answer shape the run will ask for, so it counts the longest one.
    private static readonly Lazy<int> LongestSchemaChars = new(
        () => Enum.GetValues<AuthoringOutputSchema>().Max(schema => SchemaText(schema).Length),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <inheritdoc />
    public async ValueTask<AuthoringLlmRefusal?> CheckAccessAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (options.Value.Kind == HealingProviderKind.None)
        {
            return AuthoringLlmRefusal.ProviderDisabled;
        }

        var mode = await availability.ResolveAsync(projectId, cancellationToken).ConfigureAwait(false);
        if (mode is not (HealingAvailability.Enabled or HealingAvailability.Shadow))
        {
            return AuthoringLlmRefusal.KillSwitch;
        }

        var provider = options.Value.ProviderName
            ?? throw new InvalidOperationException("the healing LLM options name no provider for the selected kind");
        var optin = await optins.FindActiveAsync(provider, projectId, cancellationToken).ConfigureAwait(false);
        return optin is null ? AuthoringLlmRefusal.NotOptedIn : null;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasCreditAsync(
        Guid orgId, string? model, long inputChars, int maxOutputTokens, CancellationToken cancellationToken) =>
        await AvailableCreditMicroAsync(orgId, cancellationToken).ConfigureAwait(false) is { } available
        && available >= CallReserveMicro(model, inputChars, maxOutputTokens);

    /// <inheritdoc />
    public async ValueTask<long?> AvailableCreditMicroAsync(Guid orgId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var account = await AiCreditReadStore.FindAccountAsync(db, orgId, monthStart, cancellationToken)
            .ConfigureAwait(false);
        if (account is null)
        {
            return null;
        }

        return account.PeriodCapMicro is { } cap
            ? Math.Min(account.BalanceMicro, Math.Max(0, cap - account.PeriodSpentMicro))
            : account.BalanceMicro;
    }

    /// <inheritdoc />
    public async ValueTask<bool> HasPendingOptInAsync(Guid projectId, CancellationToken cancellationToken) =>
        options.Value.ProviderName is { } provider
        && await optins.FindPendingAsync(provider, projectId, cancellationToken).ConfigureAwait(false) is not null;

    /// <inheritdoc />
    public long CallReserveMicro(string? model, long inputChars, int maxOutputTokens) =>
        gateway.CallReserveMicro(model, inputChars + LongestSchemaChars.Value, maxOutputTokens);

    /// <inheritdoc />
    public async Task<AuthoringLlmCallRecord> FindCallAsync(Guid orgId, Guid callId, CancellationToken cancellationToken)
    {
        var state = await db.QuerySingleOrDefaultAsync<CallStateRow>(
            AuthoringGenerationCreditSql.CallState,
            new { org_id = orgId, call_id = callId },
            cancellationToken).ConfigureAwait(false);
        return state is null
            ? new AuthoringLlmCallRecord(false, false, 0)
            : new AuthoringLlmCallRecord(state.Pending, state.Exists, state.ConsumedMicro);
    }

    /// <inheritdoc />
    public bool WouldMask(string text)
    {
        // Wrapped as the call wraps it, so the answer is the one the send would give.
        string payload;
        try
        {
            payload = prompts.Build("record", [new PromptSegment(PromptSegmentKind.Record, "record", text)]).Payload;
        }
        catch (ArgumentException)
        {
            // Too large once escaped to be sent at all; the call refuses it before any charge.
            return false;
        }

        return !string.Equals(redaction.Redact(payload).Text, payload, StringComparison.Ordinal);
    }

    /// <inheritdoc />
    public AuthoringRedaction Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var outcome = redaction.Redact(text);
        return new AuthoringRedaction(outcome.Text, outcome.Blocked);
    }

    /// <inheritdoc />
    public string RedactionVersion => RedactionRules.Version;

    /// <inheritdoc />
    public async Task<AuthoringLlmReply> InvokeAsync(Guid orgId, AuthoringLlmCall request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await gateway
            .InvokeAsync(
                orgId,
                RequestFor(request),
                cancellationToken,
                request.CallId,
                request.Accepts,
                request.MaxOutputTokens,
                request.OnRefused)
            .ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            var reason = result.Error!.Details is { Count: > 0 } details ? details[0].Reason : null;
            return new AuthoringLlmReply(null, null, null, MapRefusal(reason), reason);
        }

        var invocation = result.Value;
        return new AuthoringLlmReply(
            invocation.Result.Status,
            invocation.Result.Content,
            invocation.CallId,
            null,
            null);
    }

    /// <summary>The gateway request: the delimited envelope as payload and the closed schema's text.</summary>
    private HealingLlmRequest RequestFor(AuthoringLlmCall request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Instructions);
        if (request.Inputs is null)
        {
            throw new ArgumentException("an authoring call must name its input list", nameof(request));
        }

        if (request.Inputs.Count > AuthoringLlmLimits.MaxInputs)
        {
            throw new ArgumentException(
                $"An authoring call carries at most {AuthoringLlmLimits.MaxInputs} inputs.",
                nameof(request));
        }

        var segments = new List<PromptSegment>(request.Inputs.Count);
        var total = 0;
        foreach (var input in request.Inputs)
        {
            if (input is null || input.Text is null)
            {
                throw new ArgumentException("an authoring call input must carry its source id and text", nameof(request));
            }

            total += input.Text.Length;
            if (total > AuthoringLlmLimits.MaxTotalChars)
            {
                throw new ArgumentException(
                    $"An authoring call's inputs carry at most {AuthoringLlmLimits.MaxTotalChars} characters.",
                    nameof(request));
            }

            segments.Add(new PromptSegment(PromptSegmentKind.Record, input.SourceId, input.Text));
        }

        var context = prompts.Build(request.Instructions, segments);

        // The instructions are the platform's and the data the tenant's: the provider takes them as two parts. A call
        // with no data keeps one part, since a user message cannot be empty.
        var split = context.Body.Length > 0;
        return new HealingLlmRequest(
            request.ProjectId,
            HealingLlmPurposes.AuthoringGeneration,
            null,
            null,
            request.Model,
            request.PromptVersion,
            split ? context.Body : context.Payload,
            SchemaText(request.Schema))
        {
            SystemPrompt = split ? context.Preamble : null,
        };
    }

    /// <summary>The read row of <see cref="AuthoringGenerationCreditSql.CallState"/>.</summary>
    private sealed class CallStateRow
    {
        public bool Pending { get; set; }

        public bool Exists { get; set; }

        public long ConsumedMicro { get; set; }
    }

    private static string SchemaText(AuthoringOutputSchema schema) => schema switch
    {
        AuthoringOutputSchema.ChecklistV1 => ChecklistSchema.Value,
        AuthoringOutputSchema.TestCasesV1 => TestCasesSchema.Value,
        AuthoringOutputSchema.ChecklistTranslationV1 => ChecklistTranslationSchema.Value,
        AuthoringOutputSchema.TestCasesTranslationV1 => TestCasesTranslationSchema.Value,
        AuthoringOutputSchema.ReleaseSummaryV1 => ReleaseSummarySchema.Value,
        AuthoringOutputSchema.FailureTriageV1 => FailureTriageSchema.Value,
        _ => throw new ArgumentOutOfRangeException(
            nameof(schema),
            schema,
            "not an authoring output schema this gateway serves"),
    };

    private static AuthoringLlmRefusal MapRefusal(string? reason) => reason switch
    {
        HealingLlmRefusals.ProviderDisabled => AuthoringLlmRefusal.ProviderDisabled,
        HealingLlmRefusals.HealingDisabled => AuthoringLlmRefusal.KillSwitch,
        HealingLlmRefusals.ProviderNotApproved => AuthoringLlmRefusal.NotOptedIn,
        HealingLlmRefusals.AiCreditExhausted => AuthoringLlmRefusal.CreditExhausted,
        HealingLlmRefusals.BudgetExceeded => AuthoringLlmRefusal.BudgetExceeded,
        HealingLlmRefusals.AiSpendCapReached => AuthoringLlmRefusal.SpendCapReached,
        HealingLlmRefusals.HealingUnavailable => AuthoringLlmRefusal.ProviderKeyUnavailable,
        HealingLlmRefusals.ModelNotSupported => AuthoringLlmRefusal.ModelNotSupported,
        _ => AuthoringLlmRefusal.Other,
    };

    private static string ReadResource(string name)
    {
        using var stream = typeof(AuthoringLlmGateway).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("an authoring response schema is missing from the healing module");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
