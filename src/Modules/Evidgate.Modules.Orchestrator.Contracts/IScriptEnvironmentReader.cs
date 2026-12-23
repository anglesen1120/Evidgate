namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// The read-only environment lookup a script generation context resolves: the named environment of a project
/// and the configuration of its current revision. A caller outside Orchestrator cannot read the
/// environment tables, so it asks through this contract and judges the returned URLs itself.
/// </summary>
public interface IScriptEnvironmentReader
{
    /// <summary>
    /// The current revision of the project environment named <paramref name="environmentKey"/>, or null when the
    /// project has no such environment or the environment points at no revision. An unknown, deleted or foreign
    /// project answers null: the two are indistinguishable to the caller.
    /// </summary>
    /// <param name="projectId">The project that owns the environment.</param>
    /// <param name="environmentKey">The environment key as the caller named it.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    ValueTask<ScriptEnvironmentSnapshot?> FindCurrentAsync(
        Guid projectId,
        string environmentKey,
        CancellationToken cancellationToken);
}

/// <summary>The current revision of one environment as <see cref="IScriptEnvironmentReader"/> answers it.</summary>
/// <param name="Key">The environment key.</param>
/// <param name="RevisionHash"><c>sha256:</c> over the revision's canonical configuration.</param>
/// <param name="BaseUrls">The revision's base URLs by name; the values are untrusted stored text.</param>
public sealed record ScriptEnvironmentSnapshot(
    string Key,
    string RevisionHash,
    IReadOnlyDictionary<string, string> BaseUrls);
