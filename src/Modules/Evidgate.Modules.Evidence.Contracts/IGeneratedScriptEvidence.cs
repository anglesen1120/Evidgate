namespace Evidgate.Modules.Evidence.Contracts;

/// <summary>
/// What the page files of a generated script need to know about the script. Implemented by Authoring, which owns the
/// script and its steps; the Evidence module never reads those tables.
/// </summary>
public interface IGeneratedScriptEvidenceTargets
{
    /// <summary>
    /// The script of <paramref name="orgId"/> with that id, or null when the tenant has none. The caller compares
    /// <see cref="GeneratedScriptEvidenceTarget.ProjectId"/> with the project it was asked for.
    /// </summary>
    /// <param name="orgId">The tenant.</param>
    /// <param name="scriptId">The generated script.</param>
    /// <param name="cancellationToken">Cancels the statement.</param>
    ValueTask<GeneratedScriptEvidenceTarget?> FindAsync(Guid orgId, Guid scriptId, CancellationToken cancellationToken);
}

/// <summary>How many page files a generated script may hold.</summary>
public static class GeneratedScriptFileLimits
{
    /// <summary>Live files of one script; the database refuses the next one.</summary>
    public const int MaxFiles = 20;

    /// <summary>Screenshots a generation session takes at most.</summary>
    public const int MaxScreenshots = 10;
}

/// <summary>One generated script as a page file upload sees it.</summary>
/// <param name="ProjectId">The script's project.</param>
/// <param name="Retired">True when the script is retired and takes no new file.</param>
/// <param name="StepNos">The numbers of the script's steps.</param>
public sealed record GeneratedScriptEvidenceTarget(Guid ProjectId, bool Retired, int[] StepNos);
