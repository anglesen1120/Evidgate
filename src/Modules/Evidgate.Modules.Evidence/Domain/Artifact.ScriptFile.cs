namespace Evidgate.Modules.Evidence.Domain;

internal sealed partial class Artifact
{
    /// <summary>The most steps one page file may name.</summary>
    public const int MaxScriptSteps = 200;

    /// <summary>
    /// A new page file row of a generated script: a masked page outline or a screenshot. It belongs to the project
    /// and to that script, to no run, and is always <c>sensitive</c>. The caller has resolved the kind policy, checked
    /// the step numbers against the script and minted the key with <see cref="ArtifactKeyMinter.Script"/>.
    /// </summary>
    /// <param name="id">The artifact's own UUIDv7 id.</param>
    /// <param name="orgId">The owning organization.</param>
    /// <param name="projectId">The script's project.</param>
    /// <param name="generatedScriptId">The script that owns the file.</param>
    /// <param name="scriptStepNos">The steps bound on the page.</param>
    /// <param name="kind">One of <see cref="ArtifactKind.ScriptFileKinds"/>.</param>
    /// <param name="objectKey">The server-chosen script key.</param>
    /// <param name="mediaType">The declared media type.</param>
    /// <param name="declaredBytes">The declared size, compared at completion.</param>
    /// <param name="checksum">The declared content address.</param>
    /// <param name="ownerCredentialId">The upload's owner, <c>user:&lt;userId&gt;</c> or an API token's id.</param>
    public static Artifact CreateScriptFile(
        Guid id,
        Guid orgId,
        Guid projectId,
        Guid generatedScriptId,
        short[] scriptStepNos,
        string kind,
        string objectKey,
        string mediaType,
        long declaredBytes,
        string checksum,
        string ownerCredentialId) =>
        new(
            id,
            orgId,
            projectId,
            runId: null,
            executionKey: null,
            attemptNo: null,
            kind,
            objectKey,
            mediaType,
            checksum,
            ArtifactSensitivity.Sensitive,
            bytes: declaredBytes,
            scanState: ArtifactScanState.Pending,
            state: ArtifactState.PendingUpload,
            ownerCredentialId: ownerCredentialId,
            generatedScriptId: generatedScriptId,
            scriptStepNos: scriptStepNos);

    // A run-less row is a requirement input, a healing patch or a manual result file; a run-bound row is not the last.
    private static bool OwnerFits(string kind, Guid? runId, bool runless, Guid? manualRunCaseId)
    {
        if (runId is not null)
        {
            return manualRunCaseId is null;
        }

        return runless && (manualRunCaseId is null
            ? ArtifactKind.IsRequirement(kind) || kind == ArtifactKind.Patch
            : ArtifactKind.IsManualEvidence(kind));
    }

    private static bool ScriptOwnerFits(string kind, string sensitivity, short[]? stepNos) =>
        ArtifactKind.IsScriptFile(kind)
        && string.Equals(sensitivity, ArtifactSensitivity.Sensitive, StringComparison.Ordinal)
        && stepNos is { Length: >= 1 and <= MaxScriptSteps };
}
