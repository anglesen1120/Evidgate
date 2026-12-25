using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The subject and both bounded candidate sets one retrieval read answers with.</summary>
/// <param name="Subject">The captured subject incident.</param>
/// <param name="Candidates">Rows from both reads, the subject included; the ranker drops it and repeats.</param>
internal sealed record IncidentRetrievalSet(IncidentFacts Subject, IReadOnlyList<IncidentFacts> Candidates);

/// <summary>The persistence seam of the retrieval read: at most two statements inside the caller's tenant scope.</summary>
internal interface IIncidentRetrievalStore
{
    /// <summary>
    /// Reads the captured subject of the tenant's scope and its project, or null when it is absent or uncaptured; then
    /// the newest same-fingerprint and same-error-class incidents of that project.
    /// </summary>
    Task<IncidentRetrievalSet?> ReadAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken);
}

/// <summary><see cref="IRetrievalQuery"/> over the tenant-scoped store and the pure ranker. Nothing in production calls it.</summary>
internal sealed class IncidentRetrievalQuery(IIncidentRetrievalStore store) : IRetrievalQuery
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<RetrievedIncident>> FindAsync(
        Guid projectId, Guid incidentId, int k, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(k, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(k, IRetrievalQuery.MaxK);
        var set = await store.ReadAsync(projectId, incidentId, cancellationToken);
        if (set is null)
        {
            return [];
        }

        return [.. IncidentRanker.Rank(set.Subject, set.Candidates, k).Select(Map)];
    }

    private static RetrievedIncident Map(RankedIncident ranked) => new(
        ranked.Facts.Id,
        ranked.Facts.RunId,
        ranked.Facts.CaseId,
        ranked.Facts.Fingerprint,
        ranked.Facts.FingerprintVersion,
        ranked.Facts.ErrorClass,
        ranked.Facts.LocatorStrategy,
        ranked.Facts.OldLocator,
        ranked.Facts.OldLocatorName,
        ranked.Facts.LocatorAction,
        ranked.Facts.Engine,
        ranked.Facts.Label,
        ranked.Facts.LabelSource,
        ranked.Facts.CreatedAt,
        ranked.RankClass,
        ranked.Similarity,
        ranked.Explanation);
}
