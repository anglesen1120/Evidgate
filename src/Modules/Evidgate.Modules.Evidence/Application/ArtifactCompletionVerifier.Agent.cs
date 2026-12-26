using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Domain;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// The lease-holder half and the shared storage tail of the completion verifier: an agent or a hosted worker completes
/// only a run-bound artifact it minted through a job of the artifact's run and shard whose lease is current.
/// </summary>
internal sealed partial class ArtifactCompletionVerifier
{
    /// <summary>
    /// The agent's completion gate: the permission first, then the row's facts and the job by the artifact's run
    /// and planned shard. A row this identity did not mint, a job it never held and a stale lease answer before any
    /// storage call — the stale lease before a stored outcome is replayed.
    /// </summary>
    private async ValueTask<Result<ArtifactCompletionVerdict>> VerifyAgentAsync(
        Guid artifactId,
        JobHolder holder,
        IRequestPrincipal principal,
        CancellationToken cancellationToken)
    {
        var context = tenant.Require();

        ArtifactFacts? facts;
        PermissionDecision decision;
        AgentJob? job = null;

        // One read-only scope, disposed before the storage calls below; the job lookup reads under the same scope.
        await using (var scope = await scopes
            .BeginAsync(context.OrgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false))
        {
            decision = await permissions
                .EvaluateAsync(RequiredPermission, principal, context, cancellationToken)
                .ConfigureAwait(false);

            facts = decision.IsGranted
                ? await db
                    .QuerySingleOrDefaultAsync<ArtifactFacts>(RowFactsSql, new { artifact_id = artifactId }, cancellationToken)
                    .ConfigureAwait(false)
                : null;

            job = facts is not null && AgentOwns(facts, holder)
                ? await JobAsync(facts, holder, cancellationToken).ConfigureAwait(false)
                : null;
        }

        if (!decision.IsGranted)
        {
            return Result.Failure<ArtifactCompletionVerdict>(decision.ToError());
        }

        // An agent completes only a run-bound row it minted through its own job: another shape, an ownerless row,
        // another identity's row, a job it never held and a job of another project are the same 404.
        if (facts is null
            || job is null
            || !ArtifactRow.Matches(
                facts.RunId, facts.ManualRunCaseId, facts.GeneratedScriptId, ArtifactCompletionRow.RunBound)
            || !AgentOwns(facts, holder)
            || job.ProjectId != facts.ProjectId)
        {
            return Result.Failure<ArtifactCompletionVerdict>(AgentJobErrors.NotFound);
        }

        // A stale lease answers 409 before a stored outcome is replayed and before any storage call.
        if (job.LiveEpoch is null)
        {
            return Result.Failure<ArtifactCompletionVerdict>(AgentJobErrors.StaleLease);
        }

        return await VerifyFactsAsync(artifactId, context.OrgId, facts, ArtifactCompletionRow.RunBound, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>True when the row's owner is exactly this holder's credential.</summary>
    private static bool AgentOwns(ArtifactFacts facts, JobHolder holder) =>
        facts.OwnerCredentialId is { } owner
        && string.Equals(owner, holder.CredentialId.ToString("D"), StringComparison.Ordinal);

    /// <summary>
    /// The job the identity holds or held in this run's shard of the artifact's execution key, or null when the row
    /// is not run-bound or its key has no planned shard.
    /// </summary>
    private ValueTask<AgentJob?> JobAsync(ArtifactFacts facts, JobHolder holder, CancellationToken cancellationToken)
    {
        if (!ArtifactRow.Matches(
                facts.RunId, facts.ManualRunCaseId, facts.GeneratedScriptId, ArtifactCompletionRow.RunBound)
            || facts.RunId is not { } runId
            || string.IsNullOrEmpty(facts.ShardId))
        {
            return ValueTask.FromResult<AgentJob?>(null);
        }

        return jobs.FindByShardAsync(holder, runId, facts.ShardId, cancellationToken);
    }

    /// <summary>
    /// The shared tail: the stored outcome (a ready or rejected row is returned as it stands), the project-deleting
    /// guard, the state guard, the effective policy, the media type and then the storage verification. The caller
    /// has already checked the caller's scope and ownership and the agent's lease.
    /// </summary>
    private async ValueTask<Result<ArtifactCompletionVerdict>> VerifyFactsAsync(
        Guid artifactId,
        Guid orgId,
        ArtifactFacts facts,
        ArtifactCompletionRow shape,
        CancellationToken cancellationToken)
    {
        // A stored outcome is returned as it stands (AC5): no storage call, and the verdict mirrors the row so a
        // replay of the same key derives the identical command. It is returned before the project-deleting guard
        // (C-F4): a replay of an already committed artifact answers the stored 200 whatever the project's status
        // since, and the guard below therefore only ever refuses a row that could still be completed.
        if (string.Equals(facts.State, ArtifactState.Ready, StringComparison.Ordinal))
        {
            return Result.Success(ArtifactCompletionVerdict.Accept(facts.Bytes));
        }

        if (string.Equals(facts.State, ArtifactState.Rejected, StringComparison.Ordinal))
        {
            return Result.Success(ArtifactCompletionVerdict.Reject(facts.FailureCode));
        }

        if (string.Equals(facts.ProjectStatus, ProjectDeleted, StringComparison.Ordinal))
        {
            return Result.Failure<ArtifactCompletionVerdict>(EvidenceErrors.ProjectDeleting);
        }

        // Only the 06.1.2 §6 transitions are completable; pending_delete/deleted are the 409 the contract names.
        if (!IsCompletable(facts.State))
        {
            return Result.Failure<ArtifactCompletionVerdict>(EvidenceErrors.ArtifactStateConflict);
        }

        // The effective policy is the project's row resolved against the static per-kind defaults (06.1.2-T3.1),
        // by the same rule the mint applied. Only a kind with neither a row nor a default fails closed here. A
        // run-bound artifact was minted under its run's stored capture document; requirement-input rows have no
        // run document, so the capture switch is still re-checked for them.
        var policy = ArtifactKindDefaults.Resolve(
            facts.Kind,
            facts.MaxBytes is { } rowMaxBytes
                ? new KindPolicyRow(rowMaxBytes, facts.MediaTypes ?? [], facts.CaptureEnabled == true, facts.DefaultSensitivity ?? ArtifactSensitivity.ForKind(facts.Kind))
                : null);
        if (policy is null || (shape != ArtifactCompletionRow.RunBound && !policy.CaptureEnabled))
        {
            return Result.Failure<ArtifactCompletionVerdict>(EvidenceErrors.KindDisabled);
        }

        if (!MediaTypeAllowed(policy.MediaTypes, facts.MediaType))
        {
            return Result.Success(ArtifactCompletionVerdict.Reject(ArtifactFailureCode.MediaTypeMismatch));
        }

        return await VerifyObjectAsync(artifactId, orgId, facts, policy.MaxBytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The storage verification of one staged object (06.1.2 §5, T86 steps 2-4), outside any transaction.</summary>
    private async ValueTask<Result<ArtifactCompletionVerdict>> VerifyObjectAsync(
        Guid artifactId,
        Guid orgId,
        ArtifactFacts facts,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        // T86 step 2/3: the staging key is derived, never read from the row (T1 decision 7).
        var stagingKey = ArtifactKeyMinter.StagingKey(orgId, artifactId);
        var staging = await storage.HeadAsync(stagingKey, cancellationToken).ConfigureAwait(false);

        if (staging is not null)
        {
            if (Mismatch(staging, facts, maxBytes) is { } staged)
            {
                return Result.Success(ArtifactCompletionVerdict.Reject(staged));
            }

            // 06.3.1 AC5 / plan §7: the pending object is sniffed BEFORE the promotion, so a mismatching artifact
            // is never copied to the final key. The read is pinned to the ETag the HEAD reported (06.3.1-T2.2);
            // a prefix read that finds the staging object gone falls through to the copy.
            if (await StagingSniffFailureAsync(stagingKey, facts, staging.ETag, cancellationToken).ConfigureAwait(false)
                is { } stagingFailure)
            {
                return Result.Success(ArtifactCompletionVerdict.Reject(stagingFailure));
            }

            // T86 step 4: promote the verified bytes; a store that reports the source gone falls through to the
            // retry path instead of failing the request.
            if (await TryPromoteAsync(stagingKey, facts.ObjectKey, cancellationToken).ConfigureAwait(false))
            {
                // S-F2: the copy is not a verification, so the final key is re-verified and re-sniffed (the bytes
                // could have been swapped between the staging read and the copy).
                var promoted = await storage.HeadAsync(facts.ObjectKey, cancellationToken).ConfigureAwait(false);

                if (promoted is null)
                {
                    return Result.Success(ArtifactCompletionVerdict.Reject(ArtifactFailureCode.ObjectMissing));
                }

                return Mismatch(promoted, facts, maxBytes) is { } afterCopy
                    ? Result.Success(ArtifactCompletionVerdict.Reject(afterCopy))
                    : Result.Success(await SniffAsync(facts, promoted.ContentLength, promoted.ETag, cancellationToken).ConfigureAwait(false));
            }
        }

        // The retry path (T86, AC5): a previous attempt may have copied the bytes before its commit failed, and
        // the lifecycle may have collected the staging object since, so the final key is the only candidate left.
        var final = await storage.HeadAsync(facts.ObjectKey, cancellationToken).ConfigureAwait(false);

        if (final is null)
        {
            return Result.Success(ArtifactCompletionVerdict.Reject(ArtifactFailureCode.ObjectMissing));
        }

        return Mismatch(final, facts, maxBytes) is { } mismatched
            ? Result.Success(ArtifactCompletionVerdict.Reject(mismatched))
            : Result.Success(await SniffAsync(facts, final.ContentLength, final.ETag, cancellationToken).ConfigureAwait(false));
    }
}
