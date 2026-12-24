namespace Evidgate.Modules.Catalog.Contracts;

/// <summary>The catalogue case behind one case revision, with the name it is shown under.</summary>
/// <param name="CaseRevisionId">The revision asked for.</param>
/// <param name="CaseId">The case it belongs to.</param>
/// <param name="Name">The case's name; customer text.</param>
public sealed record CaseName(Guid CaseRevisionId, Guid CaseId, string Name);

/// <summary>Names the cases of a project's case revisions, inside the caller's tenant transaction.</summary>
public interface ICaseNameReader
{
    /// <summary>
    /// One row per revision that belongs to a case of the project; an unknown, foreign or sibling project's revision has
    /// no row. One statement whatever the number of ids.
    /// </summary>
    /// <param name="orgId">The organization.</param>
    /// <param name="projectId">The project the cases must belong to.</param>
    /// <param name="caseRevisionIds">The revisions, already bounded by the caller.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<IReadOnlyList<CaseName>> ReadAsync(
        Guid orgId,
        Guid projectId,
        IReadOnlyList<Guid> caseRevisionIds,
        CancellationToken cancellationToken);
}
