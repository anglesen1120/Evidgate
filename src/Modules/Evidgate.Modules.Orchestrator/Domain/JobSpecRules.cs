using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.BuildingBlocks.SharedKernel.Security;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Orchestrator.Domain;

/// <summary>What the writer read of the run a job document is for: its pinned revisions, declared secret references, commit and component digests.</summary>
/// <param name="SuiteRevisionId">The run's pinned suite revision.</param>
/// <param name="EnvironmentRevisionId">The run's pinned environment revision.</param>
/// <param name="SecretRefs"><c>secret:</c> references the environment revision declares.</param>
/// <param name="TestCommit">The test commit the run pinned, or null when it pinned none.</param>
/// <param name="Components">The run's component digests by name.</param>
internal sealed record JobSpecRunFacts(
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId,
    IReadOnlyList<string> SecretRefs,
    string? TestCommit,
    IReadOnlyDictionary<string, string> Components);

/// <summary>
/// The job document's server rules beyond the schema: the closed refusal reasons and the pure checks the writer
/// runs before and after it reads the run. Paths and reasons travel; a document value never does.
/// </summary>
internal static class JobSpecRules
{
    /// <summary>422 code every job-document refusal carries.</summary>
    internal const string InvalidCode = "job_spec_invalid";

    /// <summary>409 code when the hash is already stored for another run.</summary>
    internal const string RunConflictCode = "job_spec_run_conflict";

    /// <summary>500 code when a stored document no longer matches its hash or its run.</summary>
    internal const string CorruptCode = "job_spec_corrupt";

    /// <summary>Reason for any field that looks like a credential.</summary>
    internal const string SecretValueDetected = "secret_value_detected";

    /// <summary>Reason the document's namespace is not the run's.</summary>
    internal const string RunNamespaceMismatch = "run_namespace_mismatch";

    /// <summary>Reason the document's suite revision differs from the run's pinned one.</summary>
    internal const string SuiteRevisionMismatch = "suite_revision_mismatch";

    /// <summary>Reason the document's environment revision differs from the run's pinned one.</summary>
    internal const string EnvironmentRevisionMismatch = "environment_revision_mismatch";

    /// <summary>Reason a secret reference is not declared by the run's environment revision.</summary>
    internal const string SecretRefUndeclared = "secret_ref_undeclared";

    /// <summary>Reason the same secret reference appears twice.</summary>
    internal const string SecretRefDuplicate = "secret_ref_duplicate";

    /// <summary>Reason the document's commit differs from the run's test commit.</summary>
    internal const string CommitMismatch = "commit_mismatch";

    /// <summary>Reason the document's build digest is not one of the run's components.</summary>
    internal const string AppDigestMismatch = "app_digest_mismatch";

    /// <summary>Reason a record could not be serialised into a JSON document at all.</summary>
    internal const string NotSerialisable = "not_serialisable";

    /// <summary>422 <c>job_spec_invalid</c> with every refusing path and closed reason.</summary>
    internal static Error Invalid(IReadOnlyList<ErrorDetail> details) =>
        Error.Unprocessable(InvalidCode, "the job document is not acceptable for this store", details);

    /// <summary>409 <c>job_spec_run_conflict</c>: the hash belongs to another run's document.</summary>
    internal static Error RunConflict => Error.Conflict(RunConflictCode, "a job document with this hash is stored for another run");

    /// <summary>500 <c>job_spec_corrupt</c>: a stored document does not match its hash or its run.</summary>
    internal static Error Corrupt => new(CorruptCode, "the stored job document does not match its hash or its run", 500);

    /// <summary>404 for a malformed or unknown job-document hash — one answer either way.</summary>
    internal static Error SpecNotFound => Error.NotFound("no job spec with that hash is visible to this tenant");

    /// <summary>The one detail for a record the serialiser refused.</summary>
    internal static ErrorDetail SerialisationFailure => new(string.Empty, NotSerialisable);

    /// <summary>Schema verdict mapped to safe paths and reasons; the unknown member of an additional-properties error is never named.</summary>
    internal static IReadOnlyList<ErrorDetail> SchemaDetails(ContractValidationResult verdict) =>
        [.. verdict.Errors.Select(error => new ErrorDetail(JsonBody.SafePath(error), error.Reason, error.Index))];

    /// <summary>
    /// The secret-shape checks on the document's free strings: every text field and the repository URL through
    /// <see cref="SecretShape.NameHasSecretRun(string)"/> (a URL with an encoded space also for <c>token x</c> and
    /// <c>bearer x</c>), and each reference through <see cref="ParameterSecretRule.ReferenceLooksSecret(string)"/>. Hex
    /// identifiers, digests and commits are shaped by the schema and not treated as random strings here.
    /// </summary>
    internal static IReadOnlyList<ErrorDetail> SecretDetails(JobSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var details = new List<ErrorDetail>();

        // Not the shared URL rule: it tests whole path segments for randomness and refuses ordinary repository names.
        var repo = Uri.UnescapeDataString(spec.Repo);
        // Only with a space: the marker words alone (client_secret) are ordinary repository names.
        if (SecretShape.NameHasSecretRun(repo) || (repo.Contains(' ') && SecretShape.ValueHasCredentialForm(repo)))
        {
            details.Add(new ErrorDetail("/repo", SecretValueDetected));
        }
        else if (!Uri.TryCreate(spec.Repo, UriKind.Absolute, out _))
        {
            details.Add(new ErrorDetail("/repo", UrlSafety.InvalidUrl));
        }

        AddSecretText(details, "/engine/family", spec.Engine.Family);
        AddSecretText(details, "/engine/version", spec.Engine.Version);

        for (var index = 0; index < spec.Prepare.Count; index++)
        {
            if (spec.Prepare[index].Params.Directory is { } directory)
            {
                AddSecretText(details, $"/prepare/{index}/params/directory", directory);
            }
        }

        for (var index = 0; index < spec.Execute.Count; index++)
        {
            var selectors = spec.Execute[index].Params.Selectors;
            for (var position = 0; position < selectors.Count; position++)
            {
                AddSecretText(details, $"/execute/{index}/params/selectors/{position}", selectors[position]);
            }
        }

        for (var index = 0; index < spec.ArtifactPolicy.AllowPaths.Count; index++)
        {
            AddSecretText(details, $"/artifact_policy/allow_paths/{index}", spec.ArtifactPolicy.AllowPaths[index]);
        }

        for (var index = 0; index < spec.SecretRefs.Count; index++)
        {
            if (ParameterSecretRule.ReferenceLooksSecret(spec.SecretRefs[index]))
            {
                details.Add(new ErrorDetail($"/secret_refs/{index}", SecretValueDetected));
            }
        }

        return details;
    }

    /// <summary>The namespace refusal when <paramref name="runNamespace"/> is not the namespace of <paramref name="runId"/>.</summary>
    internal static ErrorDetail? NamespaceDetails(Guid runId, string runNamespace) =>
        string.Equals(runNamespace, JobSpec.NamespaceOf(runId), StringComparison.Ordinal)
            ? null
            : new ErrorDetail("/run_namespace", RunNamespaceMismatch);

    /// <summary>
    /// The comparisons with the run the document is for: pinned suite and environment revisions, declared secret
    /// references, the optional test commit (case-insensitive) and the build digest when the run carries sha256
    /// components. Nothing else of the run is compared.
    /// </summary>
    internal static IReadOnlyList<ErrorDetail> PinnedDetails(JobSpec spec, JobSpecRunFacts run)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(run);

        var details = new List<ErrorDetail>();

        if (spec.SuiteRevisionId != run.SuiteRevisionId)
        {
            details.Add(new ErrorDetail("/suite_revision_id", SuiteRevisionMismatch));
        }

        if (spec.EnvironmentRevisionId != run.EnvironmentRevisionId)
        {
            details.Add(new ErrorDetail("/environment_revision_id", EnvironmentRevisionMismatch));
        }

        var declared = new HashSet<string>(run.SecretRefs, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < spec.SecretRefs.Count; index++)
        {
            var reference = spec.SecretRefs[index];
            if (!seen.Add(reference))
            {
                details.Add(new ErrorDetail($"/secret_refs/{index}", SecretRefDuplicate));
            }
            else if (!declared.Contains(reference))
            {
                details.Add(new ErrorDetail($"/secret_refs/{index}", SecretRefUndeclared));
            }
        }

        if (run.TestCommit is not null && !string.Equals(run.TestCommit, spec.Commit, StringComparison.OrdinalIgnoreCase))
        {
            details.Add(new ErrorDetail("/commit", CommitMismatch));
        }

        var digests = run.Components.Values.Where(DigestShape.IsSha256).ToList();
        if (digests.Count > 0 && !digests.Contains(spec.AppDigest, StringComparer.Ordinal))
        {
            details.Add(new ErrorDetail("/app_digest", AppDigestMismatch));
        }

        return details;
    }

    /// <summary>One free-text field.</summary>
    private static void AddSecretText(List<ErrorDetail> details, string path, string value)
    {
        if (SecretShape.NameHasSecretRun(value))
        {
            details.Add(new ErrorDetail(path, SecretValueDetected));
        }
    }
}
