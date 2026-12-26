using System.Net;
using System.Reflection;
using Evidgate.BuildingBlocks.ObjectStorage;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Evidence.Infrastructure.Parsing;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The row facts one completion needs (06.1.2 §5, T86 step 1), read as one bounded statement (P3): the artifact's
/// state-machine facts, the kind, the declared size/checksum/media type, the final object key, the project's
/// status and the kind policy the mint used. A missing policy row leaves the four policy members null, and
/// <see cref="ArtifactKindDefaults.Resolve"/> then decides from the artifact's <see cref="Kind"/> whether the
/// static default applies or the project has disabled the kind (06.1.2-T3.1).
/// </summary>
/// <param name="State">One of <see cref="ArtifactState.All"/>.</param>
/// <param name="Bytes">The declared size, persisted at mint (T1 decision 8).</param>
/// <param name="Checksum">The declared content address, <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="MediaType">The declared media type.</param>
/// <param name="Kind">One of the 00 §7 kinds; the kind the static-default lookup is keyed by.</param>
/// <param name="ObjectKey">The final object key the row already holds (T1 decision 7).</param>
/// <param name="ProjectId">The project the artifact belongs to.</param>
/// <param name="FailureCode">The reason code of a rejected artifact; null otherwise.</param>
/// <param name="ProjectStatus">The project's status (migration 0005); <c>deleted</c> refuses the completion.</param>
/// <param name="MaxBytes">The kind policy row's size cap, or null when the project has no row for the kind (the static default then caps it).</param>
/// <param name="MediaTypes">The kind policy row's accepted media types, or null with no row (the static default's list then applies).</param>
/// <param name="CaptureEnabled">The kind policy row's capture switch, or null with no row.</param>
/// <param name="DefaultSensitivity">
/// The kind policy row's sensitivity, or null with no row. The completion itself reads only the cap, the accepted
/// types and the capture switch; the row is passed to the shared resolution whole, so the mint's and the
/// completion's resolution of one artifact cannot differ.
/// </param>
/// <param name="OwnerCredentialId">The ingest-token id that minted the row, or null for a row minted before ownership was recorded.</param>
/// <param name="RunId">The run the artifact belongs to, or null for a requirement-input artifact.</param>
/// <param name="ShardId">The planned execution's shard for the row's execution key, or null when none is planned.</param>
internal sealed record ArtifactFacts(
    string? State,
    long? Bytes,
    string Checksum,
    string MediaType,
    string Kind,
    string ObjectKey,
    Guid ProjectId,
    string? FailureCode,
    string ProjectStatus,
    long? MaxBytes,
    string[]? MediaTypes,
    bool? CaptureEnabled,
    string? DefaultSensitivity,
    string? OwnerCredentialId = null,
    Guid? RunId = null,
    Guid? ManualRunId = null,
    Guid? ManualRunCaseId = null,
    Guid? GeneratedScriptId = null,
    string? ShardId = null);

/// <summary>
/// The endpoint-side verification of one completion (06.1.2 §5, T86 steps 1-4), run BEFORE the writer command
/// dispatches: it takes the C2 <c>artifact:write</c> decision the pipeline would reach (an unauthorized caller —
/// a viewer, a non-member, a token scoped to another project — is refused here, so it can never reach the storage
/// calls), reads the row facts in a read-only tenant scope, checks the scope and the state, re-resolves the kind
/// policy (the project's row against the static per-kind defaults, 06.1.2-T3.1), then <c>HEAD</c>s the
/// staging object, verifies size/cap/checksum, sniffs its leading bytes against the declared media type before the
/// promotion (so a mismatch is never copied to the final key), promotes it to the final key, re-verifies the
/// promoted object and sniffs it again (06.3.1 AC5). Every storage call runs with NO
/// transaction open — the read scope is disposed first and the command's tenant transaction opens only after this
/// returns (00 §5.7 P5, AC4) — and the verdict it derives travels into the command, which re-reads the row and
/// guards the state again under its own transaction.
/// <para>
/// The verdict is deterministic for a given artifact, which is what lets the idempotency store replay a retry: a
/// row already <c>ready</c> or <c>rejected</c> yields the stored outcome without touching the store, so the same
/// <c>Idempotency-Key</c> hashes to the same command.
/// </para>
/// </summary>
internal sealed partial class ArtifactCompletionVerifier(
    ITenantScopeFactory scopes,
    ITenantDb db,
    IRequestTenantContextAccessor tenant,
    IPermissionEvaluator permissions,
    IObjectStorage storage,
    IAgentJobAccess jobs,
    IGeneratedScriptEvidenceTargets scripts)
{
    /// <summary>The <c>project.status</c> that refuses a completion (migration 0005, 06.4.4 AC2).</summary>
    private const string ProjectDeleted = "deleted";

    /// <summary>
    /// The permission the C2 authorization stage enforces for <see cref="CompleteArtifactUpload"/>: read from
    /// the handler's own <see cref="PermissionAttribute"/> so this endpoint-side gate and the stage can never
    /// disagree — a gate weaker than the stage would let an unauthorized caller reach the storage calls below.
    /// </summary>
    private static readonly string RequiredPermission =
        typeof(CompleteArtifactUploadHandler).GetCustomAttribute<PermissionAttribute>()?.Permission
        ?? throw new InvalidOperationException(
            "CompleteArtifactUploadHandler must declare [Permission] (00 §5.7 S2)");

    /// <summary>
    /// The permission the authoring input completion enforces, read from
    /// <see cref="Inputs.CompleteAuthoringInputHandler"/>'s own <see cref="PermissionAttribute"/>, so the
    /// endpoint-side gate and the stage can never disagree.
    /// </summary>
    internal static readonly string InputPermission =
        typeof(Inputs.CompleteAuthoringInputHandler).GetCustomAttribute<PermissionAttribute>()?.Permission
        ?? throw new InvalidOperationException(
            "CompleteAuthoringInputHandler must declare [Permission] (00 §5.7 S2)");

    /// <summary>
    /// The permission the manual result file completion enforces, read from
    /// <see cref="ManualEvidence.CompleteManualEvidenceUploadHandler"/>'s own <see cref="PermissionAttribute"/>.
    /// </summary>
    internal static readonly string ManualPermission =
        typeof(ManualEvidence.CompleteManualEvidenceUploadHandler).GetCustomAttribute<PermissionAttribute>()?.Permission
        ?? throw new InvalidOperationException(
            "CompleteManualEvidenceUploadHandler must declare [Permission] (00 §5.7 S2)");

    /// <summary>
    /// The permission the generated script's file completion enforces, read from
    /// <see cref="ScriptArtifacts.CompleteGeneratedScriptArtifactHandler"/>'s own <see cref="PermissionAttribute"/>.
    /// </summary>
    internal static readonly string ScriptPermission =
        typeof(ScriptArtifacts.CompleteGeneratedScriptArtifactHandler).GetCustomAttribute<PermissionAttribute>()?.Permission
        ?? throw new InvalidOperationException(
            "CompleteGeneratedScriptArtifactHandler must declare [Permission]");

    /// <summary>The declared-checksum prefix of the 00 §7 content address.</summary>
    private const string ChecksumPrefix = "sha256:";

    /// <summary>
    /// The row facts of one artifact, the project status and the kind policy as one statement: the artifact is
    /// visible to the scope's org through RLS, the project join also fails for another tenant, and the policy is
    /// left-joined so a project without one is still a row (and fails closed later).
    /// </summary>
    private const string RowFactsSql = """
        select a.state,
               a.bytes,
               a.checksum,
               a.media_type,
               a.kind,
               a.object_key,
               a.project_id,
               a.failure_code,
               p.status as project_status,
               kp.max_bytes,
               kp.media_types,
               kp.capture_enabled,
               kp.default_sensitivity,
               a.owner_credential_id,
               a.run_id,
               a.manual_run_id,
               a.manual_run_case_id,
               a.generated_script_id,
               pe.shard_id as shard_id
          from public.artifact a
          join public.project p on p.id = a.project_id
          left join public.artifact_kind_policy kp
            on kp.org_id = a.org_id
           and kp.project_id = a.project_id
           and kp.kind = a.kind
          left join public.planned_execution pe
            on pe.org_id = a.org_id
           and pe.run_id = a.run_id
           and pe.execution_key = a.execution_key
         where a.id = @artifact_id
        """;

    /// <summary>
    /// Verifies the object of one artifact (06.1.2 §5, T86): 403 when the caller is refused (no project in the
    /// credential, or the C2 <c>artifact:write</c> decision the pipeline would reach), 404 for an artifact that
    /// does not exist in that project, 409 for a
    /// project being deleted or a state that allows no completion, and otherwise the verdict the writer commits —
    /// a verified length, or a rejection carrying its reason.
    /// </summary>
    /// <param name="artifactId">The artifact the route addressed.</param>
    /// <param name="principal">The caller's token identity, as the C2 authorization stage would evaluate it.</param>
    /// <param name="cancellationToken">Cancels the reads and the storage calls.</param>
    /// <returns>The verdict, or the named refusal the endpoint renders as the 00 §9.2 envelope.</returns>
    public async ValueTask<Result<ArtifactCompletionVerdict>> VerifyAsync(
        Guid artifactId,
        IRequestPrincipal principal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var context = tenant.Require();

        // An agent carries no project and no lease of its own; its job decides both, so the agent gate runs first.
        if (JobHolder.From(principal) is { } holder)
        {
            return await VerifyAgentAsync(artifactId, holder, principal, cancellationToken).ConfigureAwait(false);
        }

        // The producer route names no project, so the project comes from the credential (T1 decision 10): an
        // org-scoped principal is refused before any read or storage call, so it can never probe another project's
        // artifacts.
        if (context.ProjectId is not { } projectId)
        {
            return Result.Failure<ArtifactCompletionVerdict>(EvidenceErrors.ProjectRequired);
        }

        return await VerifyAsync(
                artifactId, projectId, principal, RequiredPermission, ArtifactCompletionRow.RunBound, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies the object of one requirement-input artifact (the authoring input route): 403 when the caller is
    /// refused (a principal without the permission, or a credential scoped to a sibling project), 404 for an
    /// artifact that is not a run-less requirement row of <paramref name="projectId"/> or is not owned by the
    /// caller, 409 for a project being deleted or a state that allows no completion, and otherwise the verdict the
    /// writer commits.
    /// </summary>
    /// <param name="projectId">The project the route names.</param>
    /// <param name="artifactId">The artifact the route addressed.</param>
    /// <param name="principal">The caller's session identity, as the C2 authorization stage would evaluate it.</param>
    /// <param name="cancellationToken">Cancels the reads and the storage calls.</param>
    /// <returns>The verdict, or the named refusal the endpoint renders as the 00 §9.2 envelope.</returns>
    public async ValueTask<Result<ArtifactCompletionVerdict>> VerifyInputAsync(
        Guid projectId,
        Guid artifactId,
        IRequestPrincipal principal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var context = tenant.Require();
        if (EvidenceProjectScope.Project(projectId, principal.ProjectScope, context.ProjectId) is { } scopeError)
        {
            return Result.Failure<ArtifactCompletionVerdict>(scopeError);
        }

        return await VerifyAsync(
                artifactId, projectId, principal, InputPermission, ArtifactCompletionRow.RequirementInput, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies the object of one manual result file (the manual evidence route): 403 when the caller is refused,
    /// 404 for an artifact that is not a run-less manual file of <paramref name="runId"/>/<paramref name="runCaseId"/>
    /// and the project the caller can reach, or is not owned by the caller; 409 for a project being deleted or a
    /// state that allows no completion; otherwise the verdict the writer commits.
    /// </summary>
    /// <param name="runId">The manual run the route names.</param>
    /// <param name="runCaseId">The run case the route names.</param>
    /// <param name="artifactId">The artifact the route addressed.</param>
    /// <param name="principal">The caller's session identity.</param>
    /// <param name="cancellationToken">Cancels the reads and the storage calls.</param>
    /// <returns>The verdict, or the named refusal the endpoint renders as the envelope.</returns>
    public async ValueTask<Result<ArtifactCompletionVerdict>> VerifyManualAsync(
        Guid runId,
        Guid runCaseId,
        Guid artifactId,
        IRequestPrincipal principal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);

        return await VerifyAsync(
                artifactId,
                routeProjectId: null,
                principal,
                ManualPermission,
                ArtifactCompletionRow.ManualResult,
                cancellationToken,
                manualRunId: runId,
                manualRunCaseId: runCaseId)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies the object of one page file of a generated script: 403 when the caller is refused, 404 for an
    /// artifact that is not a file of <paramref name="scriptId"/> in <paramref name="projectId"/> or is not owned by
    /// the caller (the member, or the API token that asked for the upload); 409 for a project being deleted or a
    /// state that allows no completion; otherwise the verdict the writer commits.
    /// </summary>
    /// <param name="projectId">The project the route names.</param>
    /// <param name="scriptId">The generated script the route names.</param>
    /// <param name="artifactId">The artifact the route addressed.</param>
    /// <param name="principal">The caller's identity.</param>
    /// <param name="cancellationToken">Cancels the reads and the storage calls.</param>
    /// <returns>The verdict, or the named refusal the endpoint renders as the envelope.</returns>
    public async ValueTask<Result<ArtifactCompletionVerdict>> VerifyGeneratedScriptAsync(
        Guid projectId,
        Guid scriptId,
        Guid artifactId,
        IRequestPrincipal principal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var context = tenant.Require();
        if (EvidenceProjectScope.Project(projectId, principal.ProjectScope, context.ProjectId) is { } scopeError)
        {
            return Result.Failure<ArtifactCompletionVerdict>(scopeError);
        }

        return await VerifyAsync(
                artifactId,
                projectId,
                principal,
                ScriptPermission,
                ArtifactCompletionRow.GeneratedScript,
                cancellationToken,
                generatedScriptId: scriptId)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// The common verification: the permission gate, the row facts and the ownership and shape checks, then the
    /// storage verification of the staged object.
    /// </summary>
    /// <param name="artifactId">The artifact the route addressed.</param>
    /// <param name="routeProjectId">The project the route names, or null when the row's project decides the scope.</param>
    /// <param name="principal">The caller's identity.</param>
    /// <param name="permission">The permission the completion handler requires.</param>
    /// <param name="shape">The one row shape the route may touch.</param>
    /// <param name="cancellationToken">Cancels the reads and the storage calls.</param>
    /// <param name="manualRunId">The manual run a manual-result row must belong to.</param>
    /// <param name="manualRunCaseId">The run case a manual-result row must belong to.</param>
    /// <param name="generatedScriptId">The script a page file must belong to.</param>
    private async ValueTask<Result<ArtifactCompletionVerdict>> VerifyAsync(
        Guid artifactId,
        Guid? routeProjectId,
        IRequestPrincipal principal,
        string permission,
        ArtifactCompletionRow shape,
        CancellationToken cancellationToken,
        Guid? manualRunId = null,
        Guid? manualRunCaseId = null,
        Guid? generatedScriptId = null)
    {
        var context = tenant.Require();

        // One read-only scope, disposed before the first storage call: nothing below runs inside a transaction
        // (00 §5.7 P5), and the writer command opens its own scope when it dispatches.
        var (decision, facts, scriptRetired) = await ReadFactsAsync(
                artifactId, routeProjectId ?? context.ProjectId, principal, permission, generatedScriptId, cancellationToken)
            .ConfigureAwait(false);

        if (!decision.IsGranted)
        {
            return Result.Failure<ArtifactCompletionVerdict>(decision.ToError());
        }

        // RLS already hides another tenant's row; the project comparison hides another project's row of the same
        // org, so an unknown, a foreign and a foreign-project id are one answer and never an oracle. Each route
        // touches one row shape and one owner only. Another token or member gets the same 404 as an unknown id,
        // before the stored outcome is replayed and before any storage call, so it can neither probe nor complete or
        // reject the row.
        if (facts is null
            || !Addresses(facts, shape, manualRunId, manualRunCaseId, generatedScriptId)
            || !InScope(facts.ProjectId, routeProjectId, principal, context.ProjectId)
            || !OwnedBy(facts.OwnerCredentialId, shape, principal))
        {
            return Result.Failure<ArtifactCompletionVerdict>(EvidenceErrors.ArtifactNotFound);
        }

        // A file minted before the script was retired can no longer be completed; a stored outcome still replays.
        if (scriptRetired && IsCompletable(facts.State))
        {
            return Result.Failure<ArtifactCompletionVerdict>(EvidenceErrors.ScriptRetired);
        }

        return await VerifyFactsAsync(artifactId, context.OrgId, facts, shape, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The permission decision, the row facts and, for a generated script's file, whether its script is retired, read
    /// in one read-only tenant scope.
    /// </summary>
    private async ValueTask<(PermissionDecision Decision, ArtifactFacts? Facts, bool ScriptRetired)> ReadFactsAsync(
        Guid artifactId,
        Guid? scopeProjectId,
        IRequestPrincipal principal,
        string permission,
        Guid? generatedScriptId,
        CancellationToken cancellationToken)
    {
        var context = tenant.Require();
        await using var scope = await scopes
            .BeginAsync(context.OrgId, scopeProjectId, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);

        // The C2 authorization stage (stage 4) runs only after the verification returns, so without this gate the
        // HEAD and the COPY below would run for a caller the pipeline is about to refuse (a viewer, a
        // non-member, a token scoped to another project). The stage's own evaluator is asked here first, in
        // the same tenant scope — the membership rows the member path reads are RLS-protected — and a denial
        // returns the identical 403 the stage would produce, before any read or storage call.
        var decision = await permissions
            .EvaluateAsync(permission, principal, context, cancellationToken)
            .ConfigureAwait(false);
        if (!decision.IsGranted)
        {
            return (decision, null, false);
        }

        var facts = await db
            .QuerySingleOrDefaultAsync<ArtifactFacts>(RowFactsSql, new { artifact_id = artifactId }, cancellationToken)
            .ConfigureAwait(false);
        var retired = false;
        if (generatedScriptId is { } scriptId && facts?.GeneratedScriptId == scriptId)
        {
            var script = await scripts.FindAsync(context.OrgId, scriptId, cancellationToken).ConfigureAwait(false);
            retired = script is { Retired: true };
        }

        return (decision, facts, retired);
    }

    /// <summary>True when the row has the route's shape and belongs to the owner the route names.</summary>
    private static bool Addresses(
        ArtifactFacts facts,
        ArtifactCompletionRow shape,
        Guid? manualRunId,
        Guid? manualRunCaseId,
        Guid? generatedScriptId) =>
        ArtifactRow.Matches(facts.RunId, facts.ManualRunCaseId, facts.GeneratedScriptId, shape)
        && (shape != ArtifactCompletionRow.ManualResult
            || (facts.ManualRunId == manualRunId && facts.ManualRunCaseId == manualRunCaseId))
        && (shape != ArtifactCompletionRow.GeneratedScript || facts.GeneratedScriptId == generatedScriptId);

    /// <summary>True when this caller may complete a row of <paramref name="shape"/> recorded under <paramref name="owner"/>.</summary>
    private static bool OwnedBy(string? owner, ArtifactCompletionRow shape, IRequestPrincipal principal) => shape switch
    {
        ArtifactCompletionRow.RunBound => ArtifactOwnership.Permits(owner, principal.CredentialId),
        ArtifactCompletionRow.GeneratedScript => ArtifactRow.Owned(
            shape, owner, ArtifactOwnership.ScriptOwner(principal.UserId, principal.CredentialId)),
        _ => ArtifactOwnership.PermitsInput(owner, principal.UserId),
    };

    /// <summary>
    /// True when a row of <paramref name="projectId"/> is inside every scope the caller carries: the route's own
    /// project when it names one, otherwise the row's project against the credential and request scopes.
    /// </summary>
    private static bool InScope(
        Guid projectId,
        Guid? routeProjectId,
        IRequestPrincipal principal,
        Guid? requestProjectId) =>
        routeProjectId is { } named
            ? projectId == named
            : EvidenceProjectScope.Project(projectId, principal.ProjectScope, requestProjectId) is null;

    /// <summary>True when the state may still be completed (06.1.2 §6: <c>pending_upload</c> or <c>uploaded</c>).</summary>
    private static bool IsCompletable(string? state) =>
        string.Equals(state, ArtifactState.PendingUpload, StringComparison.Ordinal)
        || string.Equals(state, ArtifactState.Uploaded, StringComparison.Ordinal);
}
