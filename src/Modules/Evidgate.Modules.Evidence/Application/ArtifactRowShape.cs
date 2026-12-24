namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The three row shapes a completion may address: a run-bound producer artifact, a run-less requirement input and
/// a run-less manual result file. Each completion route names the one shape it may touch, so a row of another
/// shape is one 404 and can never be completed through the wrong route.
/// </summary>
internal enum ArtifactCompletionRow
{
    /// <summary>A producer artifact with a CI run.</summary>
    RunBound,

    /// <summary>A requirement input with no run.</summary>
    RequirementInput,

    /// <summary>A manual result file owned by a run case of an open manual run.</summary>
    ManualResult,
}

/// <summary>The single row-shape rule the completion writer and verifier both apply.</summary>
internal static class ArtifactRow
{
    /// <summary>The shape of a row from its two run-less owner columns.</summary>
    /// <param name="runId">The row's <c>run_id</c>.</param>
    /// <param name="manualRunCaseId">The row's <c>manual_run_case_id</c>.</param>
    public static ArtifactCompletionRow Of(Guid? runId, Guid? manualRunCaseId) =>
        runId is not null ? ArtifactCompletionRow.RunBound
        : manualRunCaseId is not null ? ArtifactCompletionRow.ManualResult
        : ArtifactCompletionRow.RequirementInput;

    /// <summary>True when <paramref name="runId"/>/<paramref name="manualRunCaseId"/> is exactly <paramref name="shape"/>.</summary>
    /// <param name="runId">The row's <c>run_id</c>.</param>
    /// <param name="manualRunCaseId">The row's <c>manual_run_case_id</c>.</param>
    /// <param name="shape">The shape the route addresses.</param>
    public static bool Matches(Guid? runId, Guid? manualRunCaseId, ArtifactCompletionRow shape) =>
        Of(runId, manualRunCaseId) == shape;

    /// <summary>
    /// True when <paramref name="callerIdentity"/> may complete a row of <paramref name="shape"/>: a run-bound row
    /// follows <see cref="ArtifactOwnership.Permits"/>, a member-owned row must carry exactly the owner recorded at
    /// mint.
    /// </summary>
    /// <param name="shape">The row shape.</param>
    /// <param name="ownerCredentialId">The row's recorded owner.</param>
    /// <param name="callerIdentity">The ingest-token id or member <c>user:&lt;id&gt;</c>.</param>
    public static bool Owned(ArtifactCompletionRow shape, string? ownerCredentialId, string? callerIdentity) =>
        shape == ArtifactCompletionRow.RunBound
            ? ArtifactOwnership.Permits(ownerCredentialId, callerIdentity)
            : callerIdentity is not null && string.Equals(ownerCredentialId, callerIdentity, StringComparison.Ordinal);
}
