using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>One attempt as <see cref="RunAttemptAsync"/> reports it to the invocation loop.</summary>
    private sealed record AttemptOutcome(
        string Status,
        string? Content,
        int Tokens,
        decimal Cost,
        bool ProviderAccount,
        Guid CallId,
        bool RetryPlanned,
        HealingLlmReservation? RetryReservation,
        string? RetryRefusal);

    /// <summary>What <see cref="SettleAttemptAsync"/> committed and whether a retry may follow.</summary>
    private sealed record SettledAttempt(
        Guid CallId,
        bool RetryPlanned,
        HealingLlmReservation? RetryReservation,
        string? RetryRefusal);

    /// <summary>
    /// One invocation's AI credit lifecycle: the reserve is taken once per call (size covers the bounded attempts) and
    /// is settled once, to the sum the attempts cost, by the transaction that writes the row carrying the call id.
    /// The state travels only in the gateway call; it never touches the database directly.
    /// </summary>
    private sealed class CallCredit
    {
        private long _consumed;
        private long _platform;

        internal CallCredit(Guid orgId, Guid projectId, Guid callId, AiAdmission admission)
        {
            OrgId = orgId;
            ProjectId = projectId;
            CallId = callId;
            Admission = admission;
            CapMicro = admission.CapMicro;
        }

        /// <summary>The ceiling, price and key the call was admitted with; every hold and settlement uses them.</summary>
        internal AiAdmission Admission { get; }

        /// <summary>The tokens one attempt holds on the project's budget.</summary>
        internal required int HoldTokens { get; init; }

        /// <summary>The opaque id both attempts of the call carry to the provider.</summary>
        internal required string SessionId { get; init; }

        /// <summary>The one instant both attempts, and any rate-limit wait, must finish by.</summary>
        internal required DateTimeOffset Deadline { get; init; }

        /// <summary>The daily ceiling this call is judged on: a lowering published before its reservation applies.</summary>
        internal long CapMicro { get; set; }

        /// <summary>Whether the reserving transaction opened the project's first budget row.</summary>
        internal bool BudgetOpened { get; set; }

        internal Guid OrgId { get; }

        internal Guid ProjectId { get; }

        /// <summary>
        /// The credit call id, chosen by the caller or minted per call; the row reporting the outcome takes it as its
        /// <c>healing_llm_call.id</c>. Earlier retry attempts keep fresh ids of their own.
        /// </summary>
        internal Guid CallId { get; }

        /// <summary>The unresolved transfer record of the attempt being made, resolved by the row that reports it.</summary>
        internal Guid? PendingIntent { get; set; }

        /// <summary>What the provider reported the attempt being recorded cost, or null when it reported nothing.</summary>
        internal long? MeteredMicro { get; set; }

        /// <summary>The whole reserve taken in the first transaction. Every settlement is capped at it.</summary>
        internal long ReservedMicro { get; set; }

        /// <summary>
        /// Whether the charge table put the call on the platform: an answer the gateway could not use, or one the
        /// switch turned off while the provider answered. Set at settlement, so it reads the attempt being recorded.
        /// </summary>
        internal bool WaiveTenantCharge { get; set; }

        /// <summary>Billable micro-credit accumulated over the attempts so far, saturated at <see cref="ReservedMicro"/>.</summary>
        internal long ConsumedMicro => WaiveTenantCharge ? 0 : Math.Min(_consumed, ReservedMicro);

        /// <summary>What the provider may have charged over the attempts so far, not capped at the hold.</summary>
        internal long PlatformMicro => _platform;

        /// <summary>The alert the last settling transaction claimed, delivered only once it committed.</summary>
        internal SpendThresholdAlert? Alert { get; set; }

        /// <summary>What one attempt may cost: a reported cost, or the per-attempt estimate when none was reported.</summary>
        internal static long AmountMicro(string status, decimal cost, bool notSent, long estimateMicro)
        {
            // Only the status the caller sees pays; a schema violation (on either attempt) and a cancelled call do not.
            if (notSent || status != HealingLlmStatuses.Ok)
            {
                return 0;
            }

            return cost > 0m ? CreditMath.ToMicro(cost) : estimateMicro;
        }

        internal void Add(long amountMicro) => _consumed = Sum(_consumed, amountMicro);

        /// <summary>Counts a sent attempt for the platform, whether or not the tenant is charged for it.</summary>
        internal void AddPlatform(long amountMicro) => _platform = Sum(_platform, amountMicro);

        private static long Sum(long total, long amountMicro) =>
            amountMicro <= 0 ? total
            : total > long.MaxValue - amountMicro ? long.MaxValue
            : total + amountMicro;
    }

    /// <summary>The errcodes the reserve trigger refuses with (migration 0147).</summary>
    private const string GlobalCapState = "EG001";

    private const string TenantCapState = "EG002";

    /// <summary>How long a slow alert sink may delay the call that crossed the threshold.</summary>
    private static readonly TimeSpan AlertTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The day's claim is already committed, so a failing sink is logged and never fails or repeats the call.</summary>
    private async Task NotifySpendAsync(SpendThresholdAlert alert)
    {
        try
        {
            await alerts.NotifyAsync(alert, CancellationToken.None)
                .AsTask()
                .WaitAsync(AlertTimeout, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogAlertFailed(exception.GetType().Name);
        }
    }

    [LoggerMessage(
        EventId = 8630,
        Level = LogLevel.Error,
        Message = "The AI spend alert sink failed ({ExceptionType}); the day's counter is the record")]
    private partial void LogAlertFailed(string exceptionType);

    /// <summary>The per-attempt estimate the budget and the credit hold, in micro-credit.</summary>
    private static long EstimateMicro(CallCredit credit, HealingLlmReservation? reservation) =>
        Math.Max(1, reservation is null ? credit.Admission.AttemptMicro : CreditMath.ToMicro(reservation.Cost));

    /// <summary>The cost the project budget holds for one attempt at the admitted price.</summary>
    private static decimal AttemptCost(AiAdmission admission) => admission.AttemptMicro / 1_000_000m;

    /// <summary>The reserve of one call: the attempt allowance, clamped to what a 64-bit amount can hold.</summary>
    private static long ReserveMicro(long attemptMicro)
    {
        var attempts = HealingLlmRequestRules.MaxAttempts;
        return attemptMicro > long.MaxValue / attempts ? long.MaxValue : attemptMicro * attempts;
    }

    // Read again after the budget lock: a call that waited there must obey a ceiling lowered meanwhile.
    private async Task<bool> ArmCurrentCapAsync(CallCredit credit, CancellationToken cancellationToken)
    {
        if (await admissions.CapMicroAsync(cancellationToken).ConfigureAwait(false) is not { } current)
        {
            return false;
        }

        credit.CapMicro = Math.Min(credit.CapMicro, current);
        await spendCap.ArmAsync(credit.CapMicro, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private async Task ReleaseHoldAsync(
        Guid projectId, HealingLlmReservation? reservation, CancellationToken cancellationToken)
    {
        if (reservation is not null)
        {
            await ledger.SettleAsync(projectId, reservation, 0, 0m, cancellationToken).ConfigureAwait(false);
        }
    }

    // A project nobody has capped gets the platform's default caps on its first paid call, in the same transaction.
    private async Task<(HealingLlmBudgetVerdict Verdict, HealingLlmReservation? Reservation)> ReserveBudgetAsync(
        Guid projectId, CallCredit credit, CancellationToken cancellationToken)
    {
        var cost = AttemptCost(credit.Admission);
        var reserved = await ledger.ReserveAsync(projectId, credit.HoldTokens, cost, cancellationToken)
            .ConfigureAwait(false);
        if (reserved.Verdict != HealingLlmBudgetVerdict.NotProvisioned || options.Value.Kind == HealingProviderKind.Mock)
        {
            return reserved;
        }

        // A concurrent first call may have opened the row instead, so the hold is tried again either way; in a
        // savepoint, because the transaction still has the audit entry of an opened row to write.
        credit.BudgetOpened = await ledger.ProvisionAsync(projectId, cancellationToken).ConfigureAwait(false);
        return await ledger.ReserveInSavepointAsync(projectId, credit.HoldTokens, cost, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Reserves the budget hold and the call's credit together, in the first attempt's short transaction. A refused
    /// budget takes no credit; a refused credit gives the budget hold back in the same transaction, so a refusal
    /// spends nothing. A hold that does not fit the platform's or the tenant's ceiling rolls the whole transaction back.
    /// </summary>
    private async Task<(HealingLlmReservation? Reservation, string? Refusal)> ReserveAsync(
        Guid orgId,
        HealingLlmRequest request,
        CallCredit credit,
        CancellationToken cancellationToken)
    {
        (HealingLlmReservation? Reservation, string? Refusal) reserved;
        try
        {
            reserved = await transactions
                .RunAsync(
                    orgId,
                    request.ProjectId,
                    async ct =>
                    {
                        credit.BudgetOpened = false;
                        credit.Alert = null;
                        var held = await HoldAsync(orgId, request, credit, ct).ConfigureAwait(false);

                        // Last, so the audit chain is locked after the credit account, as every settlement locks them.
                        if (credit.BudgetOpened)
                        {
                            await recorder.AuditBudgetOpenedAsync(request.ProjectId, ct).ConfigureAwait(false);
                        }

                        return held;
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PostgresException refused) when (refused.SqlState is GlobalCapState or TenantCapState)
        {
            return (null, refused.SqlState == GlobalCapState
                ? HealingLlmRefusals.AiSpendCapReached
                : HealingLlmRefusals.AiCreditExhausted);
        }

        if (credit.Alert is { } alert)
        {
            await NotifySpendAsync(alert).ConfigureAwait(false);
        }

        return reserved;
    }

    // The body of the reserving transaction.
    private async Task<(HealingLlmReservation? Reservation, string? Refusal)> HoldAsync(
        Guid orgId, HealingLlmRequest request, CallCredit credit, CancellationToken cancellationToken)
    {
        // The first gate, before any budget or credit hold: without an active consent nothing is reserved, masked or
        // sent, and the refused row plus its audit entry commit here with no report.
        var optin = await optins.FindActiveAsync(ProviderName, request.ProjectId, cancellationToken)
            .ConfigureAwait(false);
        if (optin is null)
        {
            await recorder
                .RecordAsync(request, credit.CallId, 1, HealingLlmStatuses.BlockedNoOptin, 0, 0m, null, ProviderName, null, cancellationToken)
                .ConfigureAwait(false);
            return (null, HealingLlmRefusals.ProviderNotApproved);
        }

        var (verdict, reservation) = await ReserveBudgetAsync(request.ProjectId, credit, cancellationToken)
            .ConfigureAwait(false);
        if (BudgetRefusal(verdict) is { } budgetReason)
        {
            return (null, budgetReason);
        }

        if (!await ArmCurrentCapAsync(credit, cancellationToken).ConfigureAwait(false))
        {
            await ReleaseHoldAsync(request.ProjectId, reservation, cancellationToken).ConfigureAwait(false);
            return (null, HealingLlmRefusals.HealingUnavailable);
        }

        var amount = ReserveMicro(credit.Admission.AttemptMicro);
        var appended = await meter
            .ReserveAsync(orgId, request.ProjectId, credit.CallId, amount, cancellationToken)
            .ConfigureAwait(false);
        if (!appended.IsSuccess)
        {
            await ReleaseHoldAsync(request.ProjectId, reservation, cancellationToken).ConfigureAwait(false);
            return (null, HealingLlmRefusals.AiCreditExhausted);
        }

        if (appended.Value.Replayed)
        {
            // The id already held a reserve: sending again would bill a second call under one id, so the budget
            // hold is given back and no provider is reached.
            await ReleaseHoldAsync(request.ProjectId, reservation, cancellationToken).ConfigureAwait(false);
            return (null, HealingLlmRefusals.CallIdReused);
        }

        credit.ReservedMicro = amount;
        credit.Alert = await spendCap.ClaimedAlertAsync(credit.CapMicro, cancellationToken).ConfigureAwait(false);
        return (reservation, null);
    }

    /// <summary>
    /// Settles the call's credit to the accumulated total in the same transaction as the reporting row, or refunds
    /// it whole when nothing is consumed. A settlement whose reserve was already settled another way (the reaper)
    /// is logged and leaves the call as recorded; a database fault is the caller's to see and leaves the reserve.
    /// </summary>
    private async Task SettleCreditAsync(CallCredit credit, Guid? rowId, CancellationToken cancellationToken)
    {
        if (credit.ReservedMicro <= 0)
        {
            return;
        }

        await spendCap.ArmAsync(credit.CapMicro, cancellationToken).ConfigureAwait(false);
        var settled = await meter
            .SettleAsync(
                credit.OrgId,
                credit.CallId,
                credit.ReservedMicro,
                credit.ConsumedMicro,
                credit.PlatformMicro,
                cancellationToken)
            .ConfigureAwait(false);
        if (!settled)
        {
            LogCreditAlreadySettled(credit.ProjectId, rowId ?? credit.CallId);
            return;
        }

        credit.Alert = await spendCap.ClaimedAlertAsync(credit.CapMicro, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs a transaction that may settle the credit, then delivers the alert it claimed and committed.</summary>
    private async Task<T> RunSettlingAsync<T>(
        CallCredit credit,
        Guid projectId,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken)
    {
        credit.Alert = null;
        var result = await transactions.RunAsync(credit.OrgId, projectId, work, cancellationToken).ConfigureAwait(false);
        if (credit.Alert is { } alert)
        {
            credit.Alert = null;
            await NotifySpendAsync(alert).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// Writes the reporting row (under <paramref name="rowId"/>, or the credit call id when this attempt reports the
    /// outcome) and settles the credit, for an exit that never reaches a final settlement transaction.
    /// </summary>
    private async Task FinishCreditAsync(
        HealingLlmRequest request,
        int attempt,
        RedactionReport report,
        CallCredit credit,
        Guid? rowId,
        HealingLlmSendProof? proof,
        CancellationToken cancellationToken)
    {
        await RunSettlingAsync(
                credit,
                request.ProjectId,
                async ct =>
                {
                    // A sent attempt that threw after the adapter was reached must still be provable even when
                    // no budget row (and therefore no reservation) backs the call.
                    if (rowId is null && proof is not null)
                    {
                        var recorded = await recorder
                            .RecordAsync(
                                request,
                                credit.CallId,
                                attempt,
                                HealingLlmStatuses.Error,
                                0,
                                0m,
                                report,
                                ProviderName,
                                proof,
                                ct)
                            .ConfigureAwait(false);
                        await ResolveIntentAsync(credit, recorded, ct).ConfigureAwait(false);
                    }

                    await SettleCreditAsync(credit, rowId ?? credit.CallId, ct).ConfigureAwait(false);
                    return true;
                },
                cancellationToken)
            .ConfigureAwait(false);
    }
}
