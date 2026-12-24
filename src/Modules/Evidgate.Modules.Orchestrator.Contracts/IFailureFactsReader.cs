namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>One attempt of one execution, as far as a report of its failure needs it.</summary>
/// <param name="Failed">True when the stored outcome is a failure: failed, timed out or errored.</param>
/// <param name="TestCaseId">The case the attempt ran.</param>
/// <param name="CaseName">The case's name.</param>
/// <param name="FailureMessage">The producer's error summary of the finished attempt, or null. Untrusted text.</param>
/// <param name="EnvironmentName">The environment the run was pinned to, or null.</param>
/// <param name="BuildLabel">Every release the run is bound to, else the tested commit, or null.</param>
public sealed record FailedAttemptFacts(
    bool Failed,
    Guid TestCaseId,
    string CaseName,
    string? FailureMessage,
    string? EnvironmentName,
    string? BuildLabel)
{
    /// <summary>The type name only: the failure message is untrusted and must not reach a log.</summary>
    public override string ToString() => nameof(FailedAttemptFacts);
}

/// <summary>The display names of an environment revision and a release of one project.</summary>
/// <param name="EnvironmentName">The environment's name, or null.</param>
/// <param name="ReleaseName">The release's name, or null.</param>
public sealed record RunLabels(string? EnvironmentName, string? ReleaseName);

/// <summary>
/// Reads what a report of a failure names, without the caller reading the run tables. Every read is bound to one
/// project of the caller's organization, runs inside the caller's tenant transaction and writes nothing.
/// </summary>
public interface IFailureFactsReader
{
    /// <summary>The attempt, or null when this project has no such attempt.</summary>
    ValueTask<FailedAttemptFacts?> FindAttemptAsync(
        Guid projectId, Guid runId, string executionKey, int attemptNo, CancellationToken cancellationToken);

    /// <summary>The names of the revision and the release, each null when absent or not this project's.</summary>
    ValueTask<RunLabels> FindLabelsAsync(
        Guid projectId, Guid? environmentRevisionId, Guid? releaseId, CancellationToken cancellationToken);
}
