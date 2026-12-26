using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// 08.5.1-T1: the attribution rules of <c>healing_llm_call</c> (migration 0054), enforced in managed code before the first
/// row is written, so a caller's mistake fails with a message instead of a PostgreSQL CHECK violation (or, worse, a row a
/// later reader has to interpret).
/// </summary>
internal static class HealingLlmRequestRules
{
    /// <summary>
    /// The attempt budget of one gateway call: the first attempt plus exactly one retry of a schema violation (AC1). A
    /// transport failure is not retried here: only the adapter resends, once, and only a refusal that names a wait.
    /// </summary>
    internal const int MaxAttempts = 2;

    /// <summary>Validates <paramref name="request"/> against the table's CHECK constraints.</summary>
    /// <param name="request">The call about to be placed.</param>
    /// <exception cref="ArgumentException">
    /// The call cannot be attributed: an unknown purpose, no project/model/prompt version, an authoring call naming an
    /// incident or candidate, or an incident-scoped purpose naming no incident.
    /// </exception>
    internal static void EnsureValid(HealingLlmRequest request)
    {
        if (request.ProjectId == Guid.Empty)
        {
            throw new ArgumentException(
                "a healing LLM call must name the project it is attributed to and costed against",
                nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Model))
        {
            throw new ArgumentException("a healing LLM call must name the model it asks for", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.PromptVersion))
        {
            throw new ArgumentException("a healing LLM call must name its prompt version (08.7.2 lineage)", nameof(request));
        }

        if (request.Payload is null)
        {
            throw new ArgumentException(
                "a healing LLM call must carry its prompt text (the gateway masks it before any send)",
                nameof(request));
        }

        if (request.Purpose is not (HealingLlmPurposes.AuthoringGeneration
            or HealingLlmPurposes.TriageHypothesis
            or HealingLlmPurposes.CandidateGeneration))
        {
            throw new ArgumentException(
                $"unknown healing LLM purpose '{request.Purpose}': "
                + $"expected one of '{HealingLlmPurposes.AuthoringGeneration}', '{HealingLlmPurposes.TriageHypothesis}', "
                + $"'{HealingLlmPurposes.CandidateGeneration}'",
                nameof(request));
        }

        if (request.Purpose == HealingLlmPurposes.AuthoringGeneration)
        {
            if (request.IncidentId is not null || request.CandidateId is not null)
            {
                throw new ArgumentException(
                    "an authoring_generation call serves a project generation and must name no incident or candidate",
                    nameof(request));
            }

            return;
        }

        if (request.IncidentId is null)
        {
            throw new ArgumentException(
                $"a healing LLM call with purpose '{request.Purpose}' must name its incident "
                + $"('{HealingLlmPurposes.AuthoringGeneration}' is the only purpose without one)",
                nameof(request));
        }
    }
}

/// <summary>
/// 08.5.1-T1: one gateway call's outcome. The gateway records every attempt and returns the last one, together with the
/// id of that row — the value a generation stores as <c>authoring_version.ai_run_id</c> so the artefact it produced is
/// attributable and costed (AC7).
/// </summary>
/// <param name="Result">
/// The accepted answer, or the failing status with no content: a refused answer never leaves the gateway (AC1). Its
/// tokens and cost are the totals over every attempt of the call, not the last attempt's alone.
/// </param>
/// <param name="CallId">The <c>healing_llm_call.id</c> of the attempt this outcome reports.</param>
internal sealed record HealingLlmInvocation(HealingLlmResult Result, Guid CallId);

/// <summary>
/// 08.5.1-T1: the provider-adapter gateway. It invokes the adapter, validates the answer against the caller-declared JSON
/// Schema, retries a schema violation exactly once (AC1), fails closed, and records one row per attempt (AC4, AC7).
/// </summary>
/// <remarks>
/// Every attempt is a two-phase unit: the budget is reserved and committed in one short tenant transaction, the provider
/// is called with no transaction and no scope open, and the real usage plus the attempt row are committed in a second one
/// (AC3). The caller therefore passes the org id and holds no tenant scope.
/// <para>
/// Before the schema is compiled and before any adapter is reached, two guards run: the deployment's provider selection
/// and the kill switch in force for the project. The budget reservation follows the schema compile. Each refusal is a
/// failed <see cref="Result{T}"/> naming one reason of <see cref="HealingLlmRefusals"/>, counts once on
/// <see cref="EvidgateTelemetry.HealingLlmRefusedMetricName"/> and writes no row — a refused call spends nothing.
/// </para>
/// <para>
/// A reservation is released in a fresh scope only for a failure before the request is sent. Once the provider call has
/// started, a throw, a cancel, a timeout or a failed settlement keeps the estimate on the project's budget and on the
/// platform's daily counter, because the provider may have billed the call. The tenant's AI credit pays only when the
/// call's final status is <c>ok</c>: an answer the schema refused (on either attempt), a call the caller cancelled, a
/// timeout and any failure cost the tenant nothing, while the project's budget and the platform's day keep what the
/// provider may have billed. A hard process kill between the phases
/// leaks until the period resets; such a leak over-counts, except that a cost above the hold that is never settled stays
/// counted on the platform only as the hold. Real usage above
/// an estimate is charged at settlement (the tenant's credit stays capped at its hold), so a call can overshoot a cap by
/// its excess. A priced model's call sends its output ceiling and holds its worst case. The reset belongs to the reset schedule.
/// </para>
/// </remarks>
internal sealed partial class HealingLlmGateway(
    IHealingLlmProvider provider,
    HealingLlmCallRecorder recorder,
    HealingOptInStore optins,
    IHealingAvailabilityResolver availability,
    HealingLlmBudgetLedger ledger,
    IAiCreditMeter meter,
    AiSpendCap spendCap,
    AiTransferIntentStore intents,
    HealingLlmTransactions transactions,
    IAiCallAdmission admissions,
    AiModelCatalog catalog,
    ITaskAlertSink alerts,
    IOptions<HealingProviderOptions> options,
    IOptions<HealingLlmOptions> llmOptions,
    IRedactionPipeline redaction,
    ProviderAccountLatch accountLatch,
    TimeProvider clock,
    ILogger<HealingLlmGateway> logger)
{
    /// <summary>Places the call and records every attempt.</summary>
    /// <param name="orgId">The tenant the call belongs to, from the caller's authenticated context.</param>
    /// <param name="request">The call; its payload is the raw prompt text, which the gateway masks before any send.</param>
    /// <param name="cancellationToken">Cancellation of the call.</param>
    /// <param name="callId">
    /// The id the call's credit is held under and its reporting row takes, or null to let the gateway choose. It names
    /// one invocation: an id whose credit was already held is refused rather than sent again.
    /// </param>
    /// <param name="accepts">
    /// A pure check of the raw answer the caller runs its own structure rules in; false means it cannot use the
    /// answer. Runs after the schema check and before settlement, so a refused answer retries once and pays nothing.
    /// </param>
    /// <param name="maxOutputTokens">The most output tokens one attempt may produce, or null for the adapter's own.</param>
    /// <returns>
    /// The outcome, with the id of the row that reports it, or the failure of a guard that refused the call.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The request cannot be attributed, or its declared schema is not a JSON Schema document. Both are refused before
    /// the provider is called, so neither spends a token nor writes a row.
    /// </exception>
    /// <exception cref="InvalidOperationException">The caller holds a tenant scope open, or the call id was already used.</exception>
    internal async Task<Result<HealingLlmInvocation>> InvokeAsync(
        Guid orgId,
        HealingLlmRequest request,
        CancellationToken cancellationToken,
        Guid? callId = null,
        Func<string, bool>? accepts = null,
        int? maxOutputTokens = null,
        Action<string>? onRefused = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (maxOutputTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxOutputTokens), "an output ceiling is a positive number");
        }


        HealingLlmRequestRules.EnsureValid(request);
        if (callId == Guid.Empty)
        {
            throw new ArgumentException("a call id must not be the empty id", nameof(callId));
        }

        var (admission, refusal) = await AdmitAsync(orgId, request, cancellationToken).ConfigureAwait(false);
        if (admission is null)
        {
            return Refuse(refusal!);
        }

        // Compiled before the first attempt: a declaration that does not compile is a caller bug, and refusing it here
        // keeps the provider, the budget and the table out of a failure that has nothing to do with them.
        var schema = HealingLlmResponseSchema.Compile(request.ResponseSchema);
        var check = new AnswerCheck(schema, accepts, onRefused);
        return await InvokeAttemptsAsync(
                orgId,
                request,
                check,
                callId ?? Guid.CreateVersion7(),
                admission with { MaxOutputTokens = maxOutputTokens },
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Masks and sizes a validated call, then runs its bounded attempts under one credit reserve and collects their spend.
    /// </summary>
    private async Task<Result<HealingLlmInvocation>> InvokeAttemptsAsync(
        Guid orgId,
        HealingLlmRequest request,
        AnswerCheck check,
        Guid callId,
        AiAdmission admission,
        CancellationToken cancellationToken)
    {
        // The caller sees what the whole call spent, not only the attempt that happened to answer last (AC7).
        var totalTokens = 0L;
        var totalCost = 0m;
        HealingLlmInvocation? last = null;

        // Masked before the reserve, so the hold is sized from the very bytes that are sent.
        var prompt = Mask(request);
        var sized = Sized(admission, request, prompt);
        var credit = new CallCredit(orgId, request.ProjectId, callId, sized)
        {
            HoldTokens = EstimatedTokens(request, prompt, sized),
            SessionId = SessionIdOf(callId),
            Deadline = clock.GetUtcNow() + llmOptions.Value.ExchangeTimeout,
        };
        HealingLlmReservation? reservation = null;

        for (var attempt = 1; ; attempt++)
        {
            if (attempt == 1)
            {
                var (reserved, refusal) = await ReserveAsync(orgId, request, credit, cancellationToken).ConfigureAwait(false);
                if (refusal is not null)
                {
                    return Refuse(refusal);
                }

                reservation = reserved;
            }

            var attemptResult = await RunAttemptAsync(orgId, request, attempt, check, reservation, credit, prompt, cancellationToken)
                .ConfigureAwait(false);

            // A revoke caught before the first send refuses the call; on a retry the recorded status answers.
            if (attempt == 1 && attemptResult.Status == HealingLlmStatuses.BlockedNoOptin)
            {
                return Refuse(HealingLlmRefusals.ProviderNotApproved);
            }

            // The account, not the call, was refused: nothing was billed and no retry helps.
            if (attemptResult.ProviderAccount)
            {
                await AlertProviderAccountAsync().ConfigureAwait(false);
                return Refuse(HealingLlmRefusals.HealingUnavailable);
            }

            // A token total that two attempts could push past int is clamped instead of wrapping negative.
            totalTokens = Math.Min(totalTokens + attemptResult.Tokens, int.MaxValue);
            totalCost += attemptResult.Cost;

            last = Invocation(attemptResult, (int)totalTokens, totalCost);

            // A refused retry leaves the first attempt's recorded failure as the outcome: it is final, and no more is spent.
            if (attemptResult.RetryRefusal is { } retryReason)
            {
                EvidgateTelemetry.RecordHealingLlmRefused(retryReason);
                return Result.Success(last);
            }

            if (attemptResult.RetryPlanned)
            {
                reservation = attemptResult.RetryReservation;
                continue;
            }

            return Result.Success(last);
        }
    }

    // Only an accepted answer carries content; the totals are the whole call's.
    private static HealingLlmInvocation Invocation(AttemptOutcome attempt, int tokens, decimal cost) =>
        new(
            new HealingLlmResult(
                attempt.Status,
                attempt.Status == HealingLlmStatuses.Ok ? attempt.Content : null,
                tokens,
                cost),
            attempt.CallId);

    /// <summary>
    /// One two-phase attempt: the reservation is already committed, the provider runs outside any transaction, and the
    /// settlement commits usage and the row together. A failure before the request is sent releases the reservation; once it may have been sent, the estimate stays charged.
    /// </summary>
    private async Task<AttemptOutcome> RunAttemptAsync(
        Guid orgId,
        HealingLlmRequest request,
        int attempt,
        AnswerCheck check,
        HealingLlmReservation? reservation,
        CallCredit credit,
        PreparedPrompt prompt,
        CancellationToken cancellationToken)
    {
        var (result, notSent, proof) = await SendAsync(orgId, request, attempt, reservation, credit, prompt, cancellationToken)
            .ConfigureAwait(false);
        Observe(result, credit.CallId);
        if (result.Unbilled)
        {
            // Refused before the model ran: zero is what it cost, not a missing number.
            result = result with { Tokens = 0, Cost = 0m };
        }

        credit.MeteredMicro = result.Unbilled ? 0
            : ReportsUsage(result) && result.Cost > 0m ? CreditMath.ToMicro(result.Cost) : null;

        var status = result.Status;
        var content = result.Content;

        // Fail closed: an empty answer, a body that is not JSON, one the declared schema refuses, or one the
        // caller's own structure check refuses is not content.
        if (status == HealingLlmStatuses.Ok && !check.Accepts(content))
        {
            check.Refused(content);
            status = HealingLlmStatuses.SchemaViolation;
            content = null;
        }

        // The tenant pays for the status the caller will see, so this follows the schema check.
        credit.Add(CallCredit.AmountMicro(status, result.Cost, notSent, EstimateMicro(credit, reservation)));
        if (!notSent && !result.Unbilled)
        {
            // Whatever the status, a sent request may be billed: the platform counts it even when the tenant pays nothing.
            credit.AddPlatform(result.Cost > 0m ? CreditMath.ToMicro(result.Cost) : EstimateMicro(credit, reservation));
        }

        if (reservation is not null && !notSent && !ReportsUsage(result))
        {
            // The adapter reports a timeout or error as a result, and a result without usage says nothing about what the
            // provider billed: charge the held estimate rather than the zeros, the real status stays on the row.
            result = result with { Tokens = reservation.Tokens, Cost = reservation.Cost };
        }

        // One fresh call answers a schema violation; a second refusal is final and the caller sees no content. An answer
        // the provider would repeat, or a repair with no time left to finish, is not paid for again.
        var willRetry = status == HealingLlmStatuses.SchemaViolation
            && attempt < HealingLlmRequestRules.MaxAttempts
            && !result.Final
            && credit.Deadline - clock.GetUtcNow() >= MinRepairTime;
        var settled = await SettleAttemptAsync(orgId, request, attempt, status, result, reservation, willRetry, credit, prompt.Report, proof)
            .ConfigureAwait(false);
        return new AttemptOutcome(
            status, content, result.Tokens, result.Cost, result.ProviderAccount, settled.CallId, settled.RetryPlanned,
            settled.RetryReservation, settled.RetryRefusal);
    }

    /// <summary>
    /// Whether a returned result says what it cost: a reported usage or a refusal before the model ran. Otherwise a
    /// timeout, an error and a result with neither tokens nor cost (absent, or replaced by the bounds check) do not.
    /// </summary>
    /// <param name="result">The result after the bounds check.</param>
    private static bool ReportsUsage(HealingLlmResult result) =>
        result.Unbilled
        || result.Usage is not null
        || (result.Status != HealingLlmStatuses.Timeout
            && result.Status != HealingLlmStatuses.Error
            && (result.Tokens > 0 || result.Cost > 0m));

    /// <summary>The destination the deployment runs: the name the tenant must have approved for the project.</summary>
    private string ProviderName =>
        options.Value.ProviderName
        ?? throw new InvalidOperationException("the healing LLM gateway ran without a selected provider");

    /// <summary>The refusal reason a budget verdict maps to, or null when the reservation was taken or is not needed.</summary>
    /// <param name="verdict">What the reservation came to.</param>
    private string? BudgetRefusal(HealingLlmBudgetVerdict verdict) => verdict switch
    {
        HealingLlmBudgetVerdict.Exceeded => HealingLlmRefusals.BudgetExceeded,
        HealingLlmBudgetVerdict.Unreadable => HealingLlmRefusals.BudgetUnreadable,

        // The offline adapter may run without a budget row, because it spends nothing.
        HealingLlmBudgetVerdict.NotProvisioned when options.Value.Kind != HealingProviderKind.Mock =>
            HealingLlmRefusals.BudgetNotProvisioned,
        _ => null,
    };

    /// <summary>
    /// The guard the call stops at before any reservation: no selected provider, a switch that forbids acting, or a
    /// published configuration that cannot serve the model. Shadow and enabled both proceed — shadow healing still
    /// analyses. Returns what the call was admitted with, or the reason it was not.
    /// </summary>
    /// <param name="orgId">The tenant the call belongs to.</param>
    /// <param name="request">The call about to be placed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task<(AiAdmission? Admission, string? Refusal)> AdmitAsync(
        Guid orgId,
        HealingLlmRequest request,
        CancellationToken cancellationToken)
    {
        if (options.Value.Kind == HealingProviderKind.None)
        {
            return (null, HealingLlmRefusals.ProviderDisabled);
        }

        var mode = await transactions
            .RunAsync(
                orgId,
                request.ProjectId,
                async ct => await availability.ResolveAsync(request.ProjectId, ct).ConfigureAwait(false),
                cancellationToken)
            .ConfigureAwait(false);

        return Acts(mode)
            ? await admissions.AdmitAsync(request.Model, cancellationToken).ConfigureAwait(false)
            : (null, HealingLlmRefusals.HealingDisabled);
    }

    private static bool Acts(HealingAvailability mode) =>
        mode is HealingAvailability.Enabled or HealingAvailability.Shadow;

    /// <summary>The refusal of one call: counted once, then returned as the typed failure.</summary>
    /// <param name="reason">One of <see cref="HealingLlmRefusals"/>' constants.</param>
    private static Result<HealingLlmInvocation> Refuse(string reason)
    {
        EvidgateTelemetry.RecordHealingLlmRefused(reason);
        return HealingLlmRefusals.Refuse(reason);
    }
}
