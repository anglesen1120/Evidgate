using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>
/// What a pool admin chose to run on the pool's agents: every job document member that does not come from the run,
/// and the platform the job needs. The projects whose runs the pool takes are rows of their own.
/// </summary>
internal sealed record ExecutionProfile(
    string Repo,
    JobSpecEngine Engine,
    string Platform,
    bool SideEffecting,
    int QueueTimeoutS,
    int ExecutionTimeoutS,
    JobSpecLimits Limits,
    IReadOnlyList<string> SecretRefs,
    JobSpecArtifactPolicy ArtifactPolicy,
    IReadOnlyList<JobSpecStep<InstallDependenciesParams>> Prepare)
{
    internal const int MaxProjects = 50;

    /// <summary>The job document of one run: this profile joined with what the run pins.</summary>
    internal JobSpec ToJobSpec(
        Guid runId,
        string commit,
        Guid suiteRevisionId,
        string appDigest,
        Guid environmentRevisionId) =>
        new(
            SchemaVersion: 1,
            RunNamespace: JobSpec.NamespaceOf(runId),
            SideEffecting,
            Repo,
            commit,
            suiteRevisionId,
            appDigest,
            environmentRevisionId,
            Engine,
            QueueTimeoutS,
            ExecutionTimeoutS,
            Limits,
            SecretRefs,
            ArtifactPolicy,
            Prepare,
            Execute: [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams([]))],
            Collect: [new JobSpecStep<NoParams>("collect_artifacts", new NoParams())],
            Cleanup: [new JobSpecStep<NoParams>("remove_run_data", new NoParams())]);

    internal JobRequirement ToRequirement(int protocolMajor) =>
        new(Engine.Family, Engine.Version, Platform, protocolMajor, NeedsCancel: true);
}
