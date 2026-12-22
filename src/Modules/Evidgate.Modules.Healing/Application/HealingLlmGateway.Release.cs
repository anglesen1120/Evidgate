using System.Data.Common;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

internal sealed partial class HealingLlmGateway
{
    /// <summary>
    /// Gives the hold and the credit reserve back and throws when the caller has cancelled. Only valid while nothing
    /// has left the process, so nothing can have been billed: after the first byte is sent the estimate stays charged instead.
    /// </summary>
    /// <param name="request">The call about to be placed.</param>
    /// <param name="attempt">The attempt number that was about to run.</param>
    /// <param name="reservation">The budget hold, or null when the adapter runs without a budget row.</param>
    /// <param name="credit">The call's credit state.</param>
    /// <param name="redacted">The payload state, whose report a retried call already redacted.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    private async Task ReleaseIfCancelledAsync(
        HealingLlmRequest request,
        int attempt,
        HealingLlmReservation? reservation,
        CallCredit credit,
        RedactedPayload redacted,
        CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
        {
            return;
        }

        await ReleaseAsync(request, attempt, reservation, credit, redacted.Outcome?.Report).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Gives the hold back in a fresh scope, whatever the caller's token says, and settles the credit: nothing more is
    /// sent, so the credit goes to what earlier attempts consumed (a refund when nothing did). A failing release is
    /// logged and not thrown, so it cannot mask the failure that made the release necessary; the leak is the bounded
    /// over-count described on the class.
    /// </summary>
    private async Task ReleaseAsync(
        HealingLlmRequest request,
        int attempt,
        HealingLlmReservation? reservation,
        CallCredit credit,
        RedactionReport? report)
    {
        try
        {
            await transactions
                .RunAsync(
                    credit.OrgId,
                    request.ProjectId,
                    async ct =>
                    {
                        await SettleBudgetAsync(request.ProjectId, reservation, 0, 0m, ct).ConfigureAwait(false);

                        if (credit.ConsumedMicro > 0)
                        {
                            // The call id row is what a consume points at; earlier attempts left only their own rows.
                            await recorder
                                .RecordAsync(
                                    request,
                                    credit.CallId,
                                    attempt,
                                    HealingLlmStatuses.Error,
                                    0,
                                    0m,
                                    report ?? new RedactionReport(RedactionRules.Version, []),
                                    ProviderName,
                                    null,
                                    ct)
                                .ConfigureAwait(false);
                        }

                        await SettleCreditAsync(credit, credit.CallId, ct).ConfigureAwait(false);
                        return true;
                    },
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException or AuditBusyException)
        {
            LogReleaseFailed(exception, request.ProjectId);
        }
    }
}
