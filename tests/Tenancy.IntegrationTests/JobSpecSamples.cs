using Evidgate.Modules.Orchestrator.Contracts;

namespace Tenancy.IntegrationTests;

/// <summary>One valid job document per test and the well-formed variants its fields are changed to.</summary>
internal static class JobSpecSamples
{
    internal const string Repo = "https://github.com/acme/checkout";

    internal const string OtherRepo = "https://github.com/acme/storefront";

    internal const string Commit = "0123456789abcdef0123456789abcdef01234567";

    internal const string OtherCommit = "fedcba9876543210fedcba9876543210fedcba98";

    /// <summary>A GitHub-token-shaped string that passes the schema and must be refused as a value.</summary>
    internal static readonly string SecretValue = "gh" + "p_abcdefghijklmnopqrstuvwxyz0123456789";

    internal static readonly string AppDigest = "sha256:" + new string('1', 64);

    internal static readonly string SecondaryDigest = "sha256:" + new string('2', 64);

    internal static readonly string EngineDigest = "sha256:" + new string('3', 64);

    internal static readonly string OtherDigest = "sha256:" + new string('4', 64);

    internal static readonly string DefaultComponents =
        $$"""{"api":"{{AppDigest}}","web":"{{SecondaryDigest}}"}""";

    /// <summary>A schema-valid document for one run, with every optional member present and one secret declared by the environment.</summary>
    internal static JobSpec Valid(Guid runId, Guid suiteRevisionId, Guid environmentRevisionId) => new(
        SchemaVersion: 1,
        RunNamespace: JobSpec.NamespaceOf(runId),
        SideEffecting: false,
        Repo: Repo,
        Commit: Commit,
        SuiteRevisionId: suiteRevisionId,
        AppDigest: AppDigest,
        EnvironmentRevisionId: environmentRevisionId,
        Engine: new JobSpecEngine("playwright", "1.50.0", EngineDigest),
        QueueTimeoutS: 300,
        ExecutionTimeoutS: 900,
        Limits: new JobSpecLimits(2048, 3600),
        SecretRefs: [],
        ArtifactPolicy: new JobSpecArtifactPolicy(["test-results", "dist"], 10_485_760, ["screenshot", "trace"], "normal"),
        Prepare: [new JobSpecStep<InstallDependenciesParams>("install_dependencies", new InstallDependenciesParams())],
        Execute: [new JobSpecStep<RunTestsParams>("run_tests", new RunTestsParams(["tests/checkout/login.spec.ts"]))],
        Collect: [new JobSpecStep<NoParams>("collect_artifacts", new NoParams())],
        Cleanup: [new JobSpecStep<NoParams>("remove_run_data", new NoParams())]);

    /// <summary>A fresh <c>sha256:</c> content address over two random GUIDs, unique per generated row.</summary>
    internal static string FreshHash() =>
        "sha256:" + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
}
