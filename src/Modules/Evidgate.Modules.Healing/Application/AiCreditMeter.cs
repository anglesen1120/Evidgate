using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The credit side of one healing call, as the gateway and the reaper drive it.</summary>
internal interface IAiCreditMeter
{
    /// <summary>Holds <paramref name="amountMicro"/> for a new call; refuses with <see cref="AiCreditWriter.ExhaustedCode"/> when the balance cannot cover it.</summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="projectId">The project the call is metered for.</param>
    /// <param name="callId">The call identity; the call row may be written only after the provider answers.</param>
    /// <param name="amountMicro">The hold size in micro-credit.</param>
    /// <param name="ct">Cancellation.</param>
    ValueTask<Result<CreditAppendOutcome>> ReserveAsync(Guid orgId, Guid projectId, Guid callId, long amountMicro, CancellationToken ct);

    /// <summary>
    /// Settles the reserve of <paramref name="callId"/>: a consume of <paramref name="consumedMicro"/> when it is positive,
    /// otherwise a full refund. A replay of the same settlement answers true and writes nothing; false means another
    /// settlement (of either kind or another amount) is already on file and nothing was written.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="callId">The call whose reserve is settled.</param>
    /// <param name="reservedMicro">The size of the hold the caller placed.</param>
    /// <param name="consumedMicro">The actual cost, 0 to <paramref name="reservedMicro"/>; zero refunds the whole hold.</param>
    /// <param name="platformMicro">
    /// What the provider may have charged Evidgate for the call: not capped at the hold, and not zero just because the
    /// tenant pays nothing. It is what stays on the platform's daily counter.
    /// </param>
    /// <param name="ct">Cancellation.</param>
    ValueTask<bool> SettleAsync(
        Guid orgId,
        Guid callId,
        long reservedMicro,
        long consumedMicro,
        long platformMicro,
        CancellationToken ct);
}

/// <summary>
/// The credit side of one healing call: a reserve before the provider is asked, then one settlement (a consume of the
/// actual cost, or a refund when nothing was spent) that releases the whole hold. Runs on the caller's open tenant
/// scope through <see cref="AiCreditWriter"/> and never opens, commits or rolls back a transaction.
/// </summary>
internal sealed class AiCreditMeter(AiCreditWriter writer) : IAiCreditMeter
{
    /// <inheritdoc />
    public ValueTask<Result<CreditAppendOutcome>> ReserveAsync(
        Guid orgId,
        Guid projectId,
        Guid callId,
        long amountMicro,
        CancellationToken ct) =>
        writer.AppendAsync(
            orgId,
            new CreditEntryRequest(CreditEntryKind.Reserve, amountMicro, callId, null, null, projectId),
            ct);

    /// <inheritdoc />
    public async ValueTask<bool> SettleAsync(
        Guid orgId,
        Guid callId,
        long reservedMicro,
        long consumedMicro,
        long platformMicro,
        CancellationToken ct)
    {
        if (reservedMicro <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservedMicro), "a reserve is positive");
        }

        if (consumedMicro < 0 || consumedMicro > reservedMicro)
        {
            throw new ArgumentOutOfRangeException(nameof(consumedMicro), "a consumption lies between zero and the reserve");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(platformMicro);

        var kind = consumedMicro == 0 ? CreditEntryKind.Refund : CreditEntryKind.Consume;
        var amount = consumedMicro == 0 ? reservedMicro : consumedMicro;
        var result = await writer.AppendAsync(
            orgId,
            new CreditEntryRequest(kind, amount, callId, null, null, PlatformMicro: platformMicro),
            ct).ConfigureAwait(false);

        if (result.IsSuccess)
        {
            return true;
        }

        if (result.Error!.Code is AiCreditWriter.AlreadySettledCode or AiCreditWriter.KeyConflictCode)
        {
            return false;
        }

        throw new InvalidOperationException(
            $"settling call {callId:D} failed: {result.Error.Code}: {result.Error.Message}");
    }
}
