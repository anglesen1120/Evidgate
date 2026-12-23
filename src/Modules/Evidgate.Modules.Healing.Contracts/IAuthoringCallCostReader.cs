namespace Evidgate.Modules.Healing.Contracts;

/// <summary>The provider-measured cost of one organization's authoring calls in a window.</summary>
/// <param name="CostMicro">Sum of the metered costs of the sent calls, every attempt included.</param>
/// <param name="Calls">Sent calls; a refused (blocked) row is not one.</param>
/// <param name="UnmeteredCalls">Sent calls with no metered cost, which make <paramref name="CostMicro"/> partial.</param>
/// <param name="BlockedCalls">Refused rows of the window.</param>
/// <param name="CountedRuns">Of the given run call ids, those whose sent call lies in the window.</param>
/// <param name="BlockedRuns">Of the given run call ids, those whose call of the window was refused.</param>
/// <param name="UnreconciledRuns">Of the counted runs, those with no credit settlement entry.</param>
public sealed record AuthoringCallCost(
    long CostMicro,
    long Calls,
    long UnmeteredCalls,
    long BlockedCalls,
    long CountedRuns,
    long BlockedRuns,
    long UnreconciledRuns);

/// <summary>Reads authoring call cost from the call log and the credit ledger; never the credit a run was billed.</summary>
public interface IAuthoringCallCostReader
{
    /// <summary>The cost of the half-open window on the ambient tenant scope.</summary>
    ValueTask<AuthoringCallCost> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        IReadOnlyList<Guid> runCallIds,
        CancellationToken cancellationToken);
}
