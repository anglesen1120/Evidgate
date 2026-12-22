using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary>
/// Records an attempt whose intent was never resolved (a crash or a failed settlement after the send): an error row at
/// the held estimate with its transfer evidence, so what left the process stays on file. It moves no budget or credit.
/// </summary>
internal sealed class AiTransferIntentResolver(AiTransferIntentStore intents, HealingLlmCallRecorder recorder)
{
    /// <summary>Records and resolves the intent on the caller's tenant transaction.</summary>
    /// <returns>False when the intent is already resolved or another pass holds it.</returns>
    internal async Task<bool> ResolveAsync(Guid intentId, CancellationToken cancellationToken)
    {
        if (await intents.LockOpenAsync(intentId, cancellationToken).ConfigureAwait(false) is not { } pending)
        {
            return false;
        }

        var request = new HealingLlmRequest(
            pending.ProjectId,
            pending.Purpose,
            pending.IncidentId,
            pending.CandidateId,
            pending.Model,
            pending.PromptVersion,
            string.Empty,
            null);
        var callId = await recorder
            .RecordAsync(
                request,
                null,
                pending.Attempt,
                HealingLlmStatuses.Error,
                pending.Tokens,
                pending.Cost,
                RedactionReport.FromJson(pending.RedactionReport),
                pending.Provider,
                new HealingLlmSendProof(pending.OptinId, pending.RequestHash, pending.Provider),
                cancellationToken)
            .ConfigureAwait(false);
        await intents.ResolveAsync(intentId, callId, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
