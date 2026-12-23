using System.Data.Common;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>
    /// The one place the payload is masked (once per call; a retry sends the same masked text), outside any
    /// transaction. A pipeline fault sends nothing, so the hold goes back whole.
    /// </summary>
    private async Task<RedactionOutcome> MaskOnceAsync(
        HealingLlmRequest request,
        int attempt,
        HealingLlmReservation? reservation,
        CallCredit credit,
        RedactedPayload redacted)
    {
        try
        {
            return redacted.Outcome ??= redaction.Redact(request.Payload);
        }
        catch
        {
            await ReleaseAsync(request, attempt, reservation, credit, redacted.Outcome?.Report).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// The second consent check, read live right before the send so a revoke committed during redaction or between
    /// attempts stops it, and the transfer record committed with it: without that commit nothing is sent. A fault or
    /// cancel here has sent nothing and gives the hold back.
    /// </summary>
    private async Task<HealingLlmSendProof?> ConsentForSendAsync(
        Guid orgId,
        HealingLlmRequest request,
        int attempt,
        HealingLlmReservation? reservation,
        CallCredit credit,
        RedactionOutcome masked,
        CancellationToken cancellationToken)
    {
        try
        {
            return await transactions
                .RunAsync(
                    orgId,
                    request.ProjectId,
                    async ct =>
                    {
                        if (await optins.FindActiveAsync(ProviderName, request.ProjectId, ct).ConfigureAwait(false) is not { } optin)
                        {
                            return null;
                        }

                        var proof = new HealingLlmSendProof(optin, HealingLlmSendProof.HashOf(masked.Text), ProviderName);
                        credit.PendingIntent = await intents
                            .InsertAsync(
                                request,
                                attempt,
                                proof,
                                masked.Report,
                                reservation?.Tokens ?? 0,
                                reservation?.Cost ?? 0m,
                                credit.CallId,
                                ct)
                            .ConfigureAwait(false);
                        return proof;
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            await ReleaseAsync(request, attempt, reservation, credit, masked.Report).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Closes the attempt's transfer record with the row that reports it, in that row's transaction.</summary>
    private async Task ResolveIntentAsync(CallCredit credit, Guid rowId, CancellationToken cancellationToken)
    {
        if (credit.PendingIntent is { } intent)
        {
            await intents.ResolveAsync(intent, rowId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Mask, then send the masked text, or send nothing when the mask could not be trusted (NotSent: it never left).
    /// The tenant's consent is read again right before the send, so a revoke committed during redaction stops it.
    /// </summary>
    private async Task<(HealingLlmResult Result, RedactionOutcome Outcome, bool NotSent, HealingLlmSendProof? Proof)> SendAsync(
        Guid orgId,
        HealingLlmRequest request,
        int attempt,
        HealingLlmReservation? reservation,
        CallCredit credit,
        RedactedPayload redacted,
        CancellationToken cancellationToken)
    {
        credit.PendingIntent = null;
        credit.MeteredMicro = null;

        // Nothing has left the process yet, so nothing can have been billed: a cancel here gives the hold back whole.
        await ReleaseIfCancelledAsync(request, attempt, reservation, credit, redacted, cancellationToken).ConfigureAwait(false);

        // After every admission guard and the budget hold, before the first byte can leave.
        var outcome = await MaskOnceAsync(request, attempt, reservation, credit, redacted).ConfigureAwait(false);

        if (outcome.Blocked)
        {
            // A secret-shaped value survived masking: no provider is reached, nothing is billed, the row says why.
            LogLeakBlocked(request.ProjectId, outcome.Report.Findings.Count);
            return (new HealingLlmResult(HealingLlmStatuses.BlockedLeak, null, 0, 0m), outcome, true, null);
        }

        // The mask runs synchronously and can outlive the caller's patience: a cancel seen now still sends nothing.
        await ReleaseIfCancelledAsync(request, attempt, reservation, credit, redacted, cancellationToken).ConfigureAwait(false);

        var proof = await ConsentForSendAsync(orgId, request, attempt, reservation, credit, outcome, cancellationToken)
            .ConfigureAwait(false);
        if (proof is null)
        {
            // The consent was revoked (or expired) since the reserve: the attempt is not sent and its row says why.
            return (new HealingLlmResult(HealingLlmStatuses.BlockedNoOptin, null, 0, 0m), outcome, true, null);
        }

        try
        {
            // Bring the provider's numbers inside the row's bounds before recording, so an unknown status or impossible cost cannot fail the INSERT.
            var answer = HealingLlmResultRules.Recordable(
                await SendToProviderAsync(request with { Payload = outcome.Text }, credit.Admission, cancellationToken)
                    .ConfigureAwait(false));
            return (answer, outcome, false, proof);
        }
        catch (HealingLlmNotSentException)
        {
            // A handler refused before the send, so nothing can have been billed: settling zero usage records the
            // error row and returns the whole hold, unlike the unknown-outcome failures below that keep it charged.
            return (new HealingLlmResult(HealingLlmStatuses.Error, null, 0, 0m), outcome, true, null);
        }
        catch
        {
            // The request may have left the process, so the provider may bill it whatever the outcome was: the budget and
            // the platform's day keep the estimate (an over-count at worst) and an error row records it. Refunding them
            // would let repeated failing calls drain past their caps.
            await ChargeEstimateAsync(orgId, request, attempt, reservation, credit, outcome.Report, proof, cancellationToken)
                .ConfigureAwait(false);
            throw;
        }
    }

    // Only the admission supplies a key, and only an adapter that reaches a real provider can present one.
    private Task<HealingLlmResult> SendToProviderAsync(
        HealingLlmRequest request, AiAdmission admission, CancellationToken cancellationToken) =>
        provider is IHealingAdmittedProvider admitted
            ? admitted.InvokeAsync(request, new HealingProviderCall(admission.Credential, admission.MaxOutputTokens), cancellationToken)
            : provider.InvokeAsync(request, cancellationToken);

    /// <summary>
    /// Commits the attempt row and the usage together. A settlement that fails keeps the hold (see the catches), except
    /// for a refused call: nothing was sent, so a settlement that rolls back gives the hold back. A schema violation with
    /// an attempt left plans the retry's budget hold inside this transaction; a refused retry settles the call here.
    /// </summary>
    private async Task<SettledAttempt> SettleAttemptAsync(
        Guid orgId,
        HealingLlmRequest request,
        int attempt,
        string status,
        HealingLlmResult result,
        HealingLlmReservation? reservation,
        bool planRetry,
        CallCredit credit,
        RedactionReport report,
        HealingLlmSendProof? proof)
    {
        var state = new SettleState { RetryPlanned = planRetry };
        try
        {
            // The provider was paid whether or not the caller is still listening, so the settlement ignores cancellation.
            var callId = await RunSettlingAsync(
                    credit,
                    request.ProjectId,
                    ct => SettleRunAsync(request, attempt, status, result, reservation, planRetry, credit, report, proof, state, ct),
                    CancellationToken.None)
                .ConfigureAwait(false);

            return new SettledAttempt(callId, state.RetryPlanned, state.RetryReservation, state.RetryRefusal);
        }
        catch when (state.RolledBack
                     && status is HealingLlmStatuses.BlockedLeak or HealingLlmStatuses.BlockedNoOptin)
        {
            // The hold was committed before the mask or the consent check and the rollback took the row, its report
            // and the audit entry with it. Nothing left the process, so the hold goes back in a fresh scope and the
            // failure still surfaces.
            await ReleaseAsync(request, attempt, reservation, credit, report).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (exception is DbException or IOException or AuditBusyException)
        {
            // The provider answered, so its usage is owed whether or not the ledger took it. The hold stays as the charge:
            // releasing after a refused or lost settlement would refund billed spend (or subtract it twice), so the
            // counters can only over-count until the period resets.
            LogSettlementUnknown(exception, request.ProjectId);
            throw;
        }
    }

    private async Task<Guid> SettleRunAsync(
        HealingLlmRequest request,
        int attempt,
        string status,
        HealingLlmResult result,
        HealingLlmReservation? reservation,
        bool planRetry,
        CallCredit credit,
        RedactionReport report,
        HealingLlmSendProof? proof,
        SettleState state,
        CancellationToken ct)
    {
        try
        {
            // Lock order in every gateway transaction is budget, credit account, then the org's audit chain. A refund
            // needs no call row, so it goes before a record that can append an audit entry (a blocked leak).
            await SettleBudgetAsync(request.ProjectId, reservation, result.Tokens, result.Cost, ct).ConfigureAwait(false);
            await ApplyChargeRuleAsync(request, status, credit, ct).ConfigureAwait(false);

            if (planRetry)
            {
                // The hold is settled first, so a refused retry is measured against real usage and makes this row final.
                var (verdict, reserved) = await ledger
                    .ReserveInSavepointAsync(request.ProjectId, EstimatedTokens(request, credit.Admission), AttemptCost(credit.Admission), ct)
                    .ConfigureAwait(false);
                // A switch turned off since the first attempt stops the retry too.
                state.RetryRefusal = Acts(await availability.ResolveAsync(request.ProjectId, ct).ConfigureAwait(false))
                    ? BudgetRefusal(verdict)
                    : HealingLlmRefusals.HealingDisabled;
                state.RetryPlanned = state.RetryRefusal is null;
                state.RetryReservation = state.RetryPlanned ? reserved : null;
                if (!state.RetryPlanned && reserved is not null)
                {
                    await ledger.SettleAsync(request.ProjectId, reserved, 0, 0m, ct).ConfigureAwait(false);
                }
            }

            var refunds = !state.RetryPlanned && credit.ConsumedMicro == 0;
            if (refunds)
            {
                await SettleCreditAsync(credit, credit.CallId, ct).ConfigureAwait(false);
            }

            Guid? rowId = state.RetryPlanned ? null : credit.CallId;
            Func<Guid, Task>? consume = refunds || state.RetryPlanned ? null : id => SettleCreditAsync(credit, id, ct);
            var recorded = await recorder
                .RecordAsync(
                    request, rowId, attempt, status, result.Tokens, result.Cost, report, ProviderName, proof, ct, consume,
                    credit.MeteredMicro)
                .ConfigureAwait(false);
            await ResolveIntentAsync(credit, recorded, ct).ConfigureAwait(false);
            return recorded;
        }
        catch
        {
            state.RolledBack = true;
            throw;
        }
    }

    /// <summary>
    /// Who pays for an authoring-generation answer, by <see cref="AuthoringChargeRule"/>. The switch is read live at
    /// settlement time, so a switch turned off while the provider answered puts the cost on the platform and the
    /// tenant's credit is not consumed (the platform's day keeps the provider's cost, as for any sent attempt).
    /// </summary>
    private async Task ApplyChargeRuleAsync(
        HealingLlmRequest request,
        string status,
        CallCredit credit,
        CancellationToken cancellationToken)
    {
        if (request.Purpose != HealingLlmPurposes.AuthoringGeneration)
        {
            return;
        }

        if (status == HealingLlmStatuses.SchemaViolation)
        {
            credit.WaiveTenantCharge =
                AuthoringChargeRule.PayerFor(AuthoringOutcome.Unusable) == AuthoringPayer.Platform;
            return;
        }

        if (status != HealingLlmStatuses.Ok)
        {
            return;
        }

        var mode = await availability.ResolveAsync(request.ProjectId, cancellationToken).ConfigureAwait(false);
        var outcome = Acts(mode) ? AuthoringOutcome.Written : AuthoringOutcome.SwitchedOff;
        credit.WaiveTenantCharge = AuthoringChargeRule.PayerFor(outcome) == AuthoringPayer.Platform;
    }

    /// <summary>Replaces the budget hold with the attempt's usage, when a hold was taken.</summary>
    private async Task SettleBudgetAsync(
        Guid projectId,
        HealingLlmReservation? reservation,
        int tokens,
        decimal cost,
        CancellationToken cancellationToken)
    {
        if (reservation is not null)
        {
            await ledger.SettleAsync(projectId, reservation, tokens, cost, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Records a call whose outcome is unknown as an error row at the held estimate and settles the budget hold to exactly
    /// that; the platform's day keeps it too, while the tenant's credit pays nothing for an unsuccessful call. Faults
    /// here are logged: the hold stays either way and must not mask the failure.
    /// </summary>
    private async Task ChargeEstimateAsync(
        Guid orgId,
        HealingLlmRequest request,
        int attempt,
        HealingLlmReservation? reservation,
        CallCredit credit,
        RedactionReport report,
        HealingLlmSendProof proof,
        CancellationToken cancellationToken)
    {
        // The platform's day keeps the estimate whatever happened; the tenant is charged nothing for a call the
        // caller cancelled, a timeout or a failure, because its final status is not ok.
        credit.AddPlatform(EstimateMicro(credit, reservation));

        var tokens = reservation?.Tokens ?? 0;
        var cost = reservation?.Cost ?? 0m;
        try
        {
            if (reservation is not null)
            {
                _ = await SettleAttemptAsync(
                        orgId,
                        request,
                        attempt,
                        HealingLlmStatuses.Error,
                        new HealingLlmResult(HealingLlmStatuses.Error, null, tokens, cost),
                        reservation,
                        false,
                        credit,
                        report,
                        proof)
                    .ConfigureAwait(false);
            }
            else
            {
                await FinishCreditAsync(request, attempt, report, credit, null, proof, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogSettlementUnknown(exception, request.ProjectId);
        }
    }

    /// <summary>Mutable facts of one attempt settlement, shared with the transaction body.</summary>
    private sealed class SettleState
    {
        internal bool RolledBack { get; set; }

        internal bool RetryPlanned { get; set; }

        internal HealingLlmReservation? RetryReservation { get; set; }

        internal string? RetryRefusal { get; set; }
    }
}
