namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>One organization's authoring counts for the phase-gate metrics; no row content.</summary>
/// <param name="ActiveDays">UTC days of the window that hold a new authoring version or a generation.</param>
/// <param name="CallRunIds">Call ids of the window's generations that placed a call and were not served from cache.</param>
/// <param name="CacheHitRuns">Generations of the window served from cache.</param>
/// <param name="NoCallRuns">Finished generations of the window, not cache hits, that placed no call.</param>
/// <param name="CoveredCases">Live manual cases linked to a live catalog case, now.</param>
/// <param name="LiveCases">Live manual cases, now.</param>
/// <param name="ManualCaseLinks">Manual-case to catalog links, now.</param>
public sealed record AuthoringGateFacts(
    IReadOnlyList<DateOnly> ActiveDays,
    IReadOnlyList<Guid> CallRunIds,
    long CacheHitRuns,
    long NoCallRuns,
    long CoveredCases,
    long LiveCases,
    long ManualCaseLinks);

/// <summary>The authoring side of the gate metrics.</summary>
public interface IAuthoringGateFactsReader
{
    /// <summary>The counts of the half-open window on the ambient tenant scope.</summary>
    ValueTask<AuthoringGateFacts> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken);
}
