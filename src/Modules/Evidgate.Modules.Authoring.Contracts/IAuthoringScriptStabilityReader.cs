namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>
/// One organization's script stability counts for the G2 gate metric; two numbers, no project, case or script id.
/// </summary>
/// <param name="ApprovedLineages">
/// Script lineages whose first approval falls in the window. A lineage is one project, manual case, case version
/// and environment name: a script rewritten by hand is a new approved script of the same lineage, not a new lineage.
/// </param>
/// <param name="StableLineages">
/// Those lineages whose first-approved script reached three green runs on one build, each green on its first
/// attempt, by the same counting rules as the script stability state. A later approved script never rescues one.
/// </param>
public sealed record AuthoringScriptStabilityFacts(long ApprovedLineages, long StableLineages);

/// <summary>The authoring side of the G2 gate metric.</summary>
public interface IAuthoringScriptStabilityReader
{
    /// <summary>The counts of the half-open approval window on the ambient tenant scope.</summary>
    ValueTask<AuthoringScriptStabilityFacts> ReadAsync(
        Guid orgId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        CancellationToken cancellationToken);
}
