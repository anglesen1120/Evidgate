using System.Text.Json.Serialization;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>
/// The document a hosted job executes (<c>contracts/schemas/jobspec.v2.json</c>): one approved script revision, the
/// sites it may reach and fixed limits. It has no member for a repository, a command or an image name.
/// </summary>
internal sealed record HostedJobSpec(
    int SchemaVersion,
    string RunNamespace,
    bool SideEffecting,
    HostedJobSource Source,
    IReadOnlyList<string> AllowedOrigins,
    string StartOrigin,
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId,
    string AppDigest,
    string ImageDigest,
    int QueueTimeoutS,
    int ExecutionTimeoutS,
    HostedJobLimits Limits)
{
    internal const int Version = 2;

    /// <summary>The runner refuses a source of another kind, so a later kind cannot be read as a script.</summary>
    internal const string ScriptRevisionSource = "script_revision";
}

/// <summary>Where the test code comes from.</summary>
internal sealed record HostedJobSource(
    string Kind,
    Guid ScriptRevisionId,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>What one hosted job may use; the same for every job until limits become a product setting.</summary>
internal sealed record HostedJobLimits(int CpuCount, int MemoryMb, int MaxProcesses, int DiskMb, int WallClockS)
{
    internal const int ExecutionSeconds = 15 * 60;

    internal static HostedJobLimits Fixed { get; } = new(2, 2048, 512, 1024, ExecutionSeconds);
}
