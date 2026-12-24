namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// The document an agent executes, stored once under its content hash and never edited. It serialises with
/// <c>SnakeCaseLower</c> names to <c>contracts/schemas/jobspec.v1.json</c>, which holds the shape rules.
/// </summary>
/// <param name="SchemaVersion">Always 1.</param>
/// <param name="RunNamespace">The run's namespace, <see cref="NamespaceOf"/>; a document for another run is refused.</param>
/// <param name="SideEffecting">True when the job changes state outside its workspace, so cleanup must be confirmed.</param>
/// <param name="Repo">The test repository over https, without credentials.</param>
/// <param name="Commit">The full lower-case commit id.</param>
/// <param name="SuiteRevisionId">The run's pinned suite revision.</param>
/// <param name="AppDigest">The build under test, <c>sha256:</c> + 64 hex.</param>
/// <param name="EnvironmentRevisionId">The run's pinned environment revision.</param>
/// <param name="Engine">The engine, pinned to one version and image.</param>
/// <param name="QueueTimeoutS">Seconds a job may wait to be claimed.</param>
/// <param name="ExecutionTimeoutS">Seconds a claimed job may run.</param>
/// <param name="Limits">Resource limits of the workspace.</param>
/// <param name="SecretRefs"><c>secret:</c> references the environment revision declares; never values.</param>
/// <param name="ArtifactPolicy">What collection may take.</param>
/// <param name="Prepare">Operations before the tests.</param>
/// <param name="Execute">The test operations.</param>
/// <param name="Collect">Artifact collection.</param>
/// <param name="Cleanup">Removal of what the run created.</param>
public sealed record JobSpec(
    int SchemaVersion,
    string RunNamespace,
    bool SideEffecting,
    string Repo,
    string Commit,
    Guid SuiteRevisionId,
    string AppDigest,
    Guid EnvironmentRevisionId,
    JobSpecEngine Engine,
    int QueueTimeoutS,
    int ExecutionTimeoutS,
    JobSpecLimits Limits,
    IReadOnlyList<string> SecretRefs,
    JobSpecArtifactPolicy ArtifactPolicy,
    IReadOnlyList<JobSpecStep<InstallDependenciesParams>> Prepare,
    IReadOnlyList<JobSpecStep<RunTestsParams>> Execute,
    IReadOnlyList<JobSpecStep<NoParams>> Collect,
    IReadOnlyList<JobSpecStep<NoParams>> Cleanup)
{
    /// <summary>The one namespace a run's documents carry, so two runs never share a stored document.</summary>
    public static string NamespaceOf(Guid runId) => $"run-{runId:n}";
}

/// <summary>The engine a job runs on.</summary>
/// <param name="Family">The engine family, e.g. <c>playwright</c>.</param>
/// <param name="Version">One exact version.</param>
/// <param name="ImageDigest">The engine image, <c>sha256:</c> + 64 hex.</param>
public sealed record JobSpecEngine(string Family, string Version, string ImageDigest);

/// <summary>Resource limits of a job.</summary>
/// <param name="MemoryMb">Memory in MiB.</param>
/// <param name="WallClockS">Wall-clock seconds.</param>
/// <param name="CpuMs">CPU milliseconds; no CPU bound when null.</param>
public sealed record JobSpecLimits(int MemoryMb, int WallClockS, int? CpuMs = null);

/// <summary>What collection may take from the workspace.</summary>
/// <param name="AllowPaths">Workspace-relative files or directories.</param>
/// <param name="MaxBytes">The size cap over everything collected.</param>
/// <param name="Kinds">Run artifact kinds.</param>
/// <param name="DefaultSensitivity"><c>normal</c> or <c>sensitive</c>.</param>
public sealed record JobSpecArtifactPolicy(
    IReadOnlyList<string> AllowPaths,
    long MaxBytes,
    IReadOnlyList<string> Kinds,
    string DefaultSensitivity);

/// <summary>One phase entry: an operation of the phase's closed list and its typed parameters.</summary>
/// <typeparam name="TParams">The operation's parameters.</typeparam>
/// <param name="Operation">The operation name.</param>
/// <param name="Params">Its parameters.</param>
public sealed record JobSpecStep<TParams>(string Operation, TParams Params)
    where TParams : class;

/// <summary>Parameters of <c>install_dependencies</c>.</summary>
/// <param name="Directory">The workspace-relative directory to install in; the repository root when null.</param>
public sealed record InstallDependenciesParams(string? Directory = null);

/// <summary>Parameters of <c>run_tests</c>.</summary>
/// <param name="Selectors">Test files with an optional <c>:line[:column]</c>; empty runs the whole suite revision.</param>
public sealed record RunTestsParams(IReadOnlyList<string> Selectors);

/// <summary>The parameters of an operation that takes none.</summary>
public sealed record NoParams;
