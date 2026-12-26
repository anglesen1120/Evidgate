using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Authoring.Domain;
using Evidgate.Modules.Authoring.Infrastructure.Persistence;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

internal sealed partial class GenerationRunStore
{
    private sealed record SettlePlan(
        GenerationTerminal Terminal,
        string OutputRefsJson,
        int DraftCount,
        bool Rollback,
        string FailureCode,
        bool Retryable);

    /// <summary>
    /// Settles one running generation row after its call returned or failed: maps the outcome, re-checks access on an
    /// ok answer, parses the output before any write, appends the drafts in one batch and records the one audit entry.
    /// The cost and call row come from the ledger, never from the reply. A canceled row accepts only the call id and
    /// cost that were still in flight, once. While the call is not settled, nothing is written and the task defers.
    /// </summary>
    /// <param name="orgId">The organization from the task envelope.</param>
    /// <param name="projectId">The project of the stored row.</param>
    /// <param name="generationId">The generation row, which is also its call id.</param>
    /// <param name="answer">The reply, the failure or the stored answer of the run.</param>
    /// <param name="lastAttempt">True when a contended draft write must end the row instead of being retried.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>How the attempt ended; <see cref="SettleResult.Retry"/> means nothing was written.</returns>
    internal async Task<SettleResult> SettleAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        RunAnswer answer,
        bool lastAttempt,
        CancellationToken cancellationToken)
    {
        var scope = await scopes
            .BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        var disposed = false;
        try
        {
            using (audit.BeginUnit())
            {
                var row = await LockRowAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    return SettleResult.Done;
                }

                if (!string.Equals(row.State, "running", StringComparison.Ordinal))
                {
                    return string.Equals(row.State, "canceled", StringComparison.Ordinal)
                        ? await SettleCanceledAsync(scope, orgId, row, cancellationToken).ConfigureAwait(false)
                        : SettleResult.Done;
                }

                // Only a running row reaches this, and whatever commits below ends it, so the claim is recorded once.
                var lost = await RecordClaimAsync(orgId, row, answer.Claim, cancellationToken).ConfigureAwait(false);
                var call = await gateway.FindCallAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
                if (call.Pending)
                {
                    return await DeferPendingAsync(scope, orgId, row, answer, call, lost, cancellationToken).ConfigureAwait(false);
                }

                var plan = await DecideAsync(orgId, projectId, row, answer, call, generationId, cancellationToken).ConfigureAwait(false);
                if (plan.Rollback)
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                    disposed = true;
                    return plan.Retryable && !lastAttempt
                        ? SettleResult.Retry
                        : await FinishRolledBackAsync(orgId, projectId, generationId, plan, answer.Claim, cancellationToken)
                            .ConfigureAwait(false);
                }

                var terminal = GenerationRunMapping.WithCall(plan.Terminal, call, generationId);
                if (await FinishWithAuditAsync(scope, orgId, row, terminal, plan.OutputRefsJson, plan.DraftCount, cancellationToken)
                        .ConfigureAwait(false))
                {
                    EvidgateTelemetry.RecordInjectionEventsLost(lost);
                }

                return SettleResult.Done;
            }
        }
        finally
        {
            if (!disposed)
            {
                await scope.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // A call whose ledger figures are still open cannot be settled finally. A failure ends the row at once with no
    // cost so the late-record path can fill it; any other answer leaves the row running for a later claim.
    private async Task<SettleResult> DeferPendingAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        RunAnswer answer,
        AuthoringLlmCallRecord call,
        int lost,
        CancellationToken cancellationToken)
    {
        var early = EarlyTerminal(answer);
        if (early is null || !string.Equals(early.State, "failed", StringComparison.Ordinal))
        {
            return SettleResult.Deferred;
        }

        var terminal = GenerationRunMapping.WithCall(early, call, row.Id);
        if (await FinishWithAuditAsync(scope, orgId, row, terminal, "[]", 0, cancellationToken).ConfigureAwait(false))
        {
            EvidgateTelemetry.RecordInjectionEventsLost(lost);
        }

        return SettleResult.Deferred;
    }

    private async Task<SettleResult> SettleCanceledAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        CancellationToken cancellationToken)
    {
        if (row.CostMicro is not null)
        {
            return SettleResult.Done;
        }

        var call = await gateway.FindCallAsync(orgId, row.Id, cancellationToken).ConfigureAwait(false);
        if (call.Pending)
        {
            return SettleResult.Deferred;
        }

        await RecordLateAsync(scope, orgId, row, call, cancellationToken).ConfigureAwait(false);
        return SettleResult.Done;
    }

    private async Task<SettlePlan> DecideAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        RunAnswer answer,
        AuthoringLlmCallRecord call,
        Guid generationId,
        CancellationToken cancellationToken)
    {
        var cached = answer.CachedContent;
        if (cached is null && EarlyTerminal(answer) is { } early)
        {
            return Plain(early);
        }

        // Asked again for a stored answer too: consent or the kill switch may have changed since the claim.
        if (await gateway.CheckAccessAsync(projectId, cancellationToken).ConfigureAwait(false) is { } access)
        {
            return Plain(GenerationRunMapping.FromPostCallAccess(access));
        }

        // A profile retired while the run was in flight publishes nothing; the call already placed stays paid.
        if (RoleProfilePin.Parse(row.RoleProfileRef) is { Source: RoleProfilePin.CustomSource } pinned
            && await inputs.RetiredAsync(orgId, projectId, pinned.Id, cancellationToken).ConfigureAwait(false))
        {
            return Plain(GenerationRunMapping.FromValidationFailure(
                "input_unavailable", GenerationRunMapping.ValidateStage));
        }

        if (cached is null && !call.Exists)
        {
            return Plain(GenerationRunMapping.FromValidationFailure(
                "llm_call_missing", GenerationRunMapping.ValidateStage));
        }

        var content = cached ?? answer.Reply!.Content;
        var (output, targets, refusal) = await ReadAnswerAsync(orgId, projectId, row, content, answer.Sent, cancellationToken)
            .ConfigureAwait(false);
        if (output is null)
        {
            return Plain(refusal!);
        }

        // The writer accepts drafts without a call only for a row already marked as served from the cache.
        if (cached is not null)
        {
            await db.ExecuteAsync(
                AuthoringGenerationSql.MarkCacheHit,
                new { org_id = orgId, id = row.Id },
                cancellationToken).ConfigureAwait(false);
        }

        var written = await WriteOutputAsync(
            orgId, projectId, row, output, targets, answer.Sent, cached is not null, cancellationToken).ConfigureAwait(false);
        if (!written.Ok)
        {
            return RolledBack(written);
        }

        await RememberAsync(orgId, row, content!, cached is not null, cancellationToken).ConfigureAwait(false);
        var terminal = cached is null ? GenerationRunMapping.Succeeded() : GenerationRunMapping.ServedFromCache();
        return new SettlePlan(terminal, written.OutputRefsJson, output.Count, Rollback: false, string.Empty, false);
    }

    // The writer refused: nothing it did may stay, and the run records why on a fresh transaction.
    private static SettlePlan RolledBack(DraftWriteResult written) =>
        new(
            new GenerationTerminal(
                "failed", "error", GenerationRunMapping.ValidateStage, written.FailureCode, written.Retryable, null, null),
            "[]",
            0,
            Rollback: true,
            written.FailureCode,
            written.Retryable);

    // Inside the draft transaction: an answer is stored only when its drafts are, and a hit counts only when it wrote.
    private async Task RememberAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        string content,
        bool hit,
        CancellationToken cancellationToken)
    {
        if (hit)
        {
            await cache.CountHitAsync(orgId, row.ProjectId, row.CacheKey, cancellationToken).ConfigureAwait(false);
            return;
        }

        // A row queued under an older prompt or schema was answered by today's instructions: not worth keeping.
        var spec = RunSpec(row);
        if (spec is null
            || !string.Equals(spec.PromptVersion, row.PromptVersion, StringComparison.Ordinal)
            || !string.Equals(spec.OutputSchemaVersion, row.OutputSchemaVersion, StringComparison.Ordinal)
            || SettingsPin.Parse(row.AiSettingsRef) is not { } settings)
        {
            return;
        }

        var profile = RoleProfilePin.Parse(row.RoleProfileRef);
        if ((profile?.ContentHash ?? RoleProfilePin.UnprofiledHashOf(row.RoleProfileRef)) is not { } roleHash)
        {
            return;
        }

        var note = profile is null
            ? null
            : await uses.RunNoteAsync(orgId, row.Id, cancellationToken).ConfigureAwait(false);
        await cache.StoreAsync(
            orgId,
            row,
            new GenerationCachedHashes(settings.ContentHash, roleHash, note?.Hash ?? GenerationCacheKey.NoRunNoteHash),
            content,
            cancellationToken).ConfigureAwait(false);
    }

    // Maps the outcomes that do not depend on validating the answer; null means the reply asks for a real answer.
    private static GenerationTerminal? EarlyTerminal(RunAnswer answer)
    {
        var (reply, failureToken, _) = answer;
        if (failureToken is not null)
        {
            return GenerationRunMapping.FromFailureToken(failureToken);
        }

        if (answer.CachedContent is not null)
        {
            return null;
        }

        if (reply is null)
        {
            return new GenerationTerminal(
                "failed", "error", GenerationRunMapping.GenerateStage, "llm_call_error", true, null, null);
        }

        if (reply.Refusal is not null)
        {
            return GenerationRunMapping.FromRefusal(reply);
        }

        return string.Equals(reply.Status, HealingLlmStatuses.Ok, StringComparison.Ordinal)
            ? null
            : GenerationRunMapping.FromStatus(reply);
    }

    private static SettlePlan Plain(GenerationTerminal terminal) =>
        new(terminal, "[]", 0, Rollback: false, string.Empty, false);

    private async Task<AiSettingsPriorityCriteria?> ReadCriteriaAsync(
        Guid orgId,
        Guid projectId,
        string settingsRefJson,
        CancellationToken cancellationToken)
    {
        if (SettingsPin.Parse(settingsRefJson) is not { } pin)
        {
            return null;
        }

        var document = await inputs.PinnedSettingsAsync(orgId, projectId, pin, cancellationToken).ConfigureAwait(false);
        return document?.PriorityCriteria;
    }

    private async Task<int> RecordClaimAsync(
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        InjectionSignal? claim,
        CancellationToken cancellationToken) =>
        claim is null
            ? 0
            : await InjectionAttemptEvents
                .RecordAsync(db, orgId, row.ProjectId, row.Id, [claim], cancellationToken)
                .ConfigureAwait(false);

    private async Task<SettleResult> FinishRolledBackAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        SettlePlan plan,
        InjectionSignal? claim,
        CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using (audit.BeginUnit())
        {
            var row = await LockRowAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
            if (row is not null && string.Equals(row.State, "canceled", StringComparison.Ordinal))
            {
                // A cancel committed after the draft rollback: the paid call is still recorded.
                return await SettleCanceledAsync(scope, orgId, row, cancellationToken).ConfigureAwait(false);
            }

            if (row is null || !string.Equals(row.State, "running", StringComparison.Ordinal))
            {
                return SettleResult.Done;
            }

            var lost = await RecordClaimAsync(orgId, row, claim, cancellationToken).ConfigureAwait(false);
            var call = await gateway.FindCallAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
            var terminal = GenerationRunMapping.WithCall(plan.Terminal, call, generationId);
            if (await FinishWithAuditAsync(scope, orgId, row, terminal, "[]", 0, cancellationToken).ConfigureAwait(false))
            {
                EvidgateTelemetry.RecordInjectionEventsLost(lost);
            }
            return call.Pending ? SettleResult.Deferred : SettleResult.Done;
        }
    }

    /// <summary>
    /// Ends a running row whose settlement itself faulted, once, from the ledger's figures. A row another actor already
    /// finished is left as it is; a canceled row gets its late call recorded. Returns <see cref="SettleResult.Deferred"/>
    /// when the call is still open.
    /// </summary>
    internal async Task<SettleResult> FailSettledAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        string failureToken,
        InjectionSignal? claim,
        CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId, readOnlyTransaction: false, cancellationToken)
            .ConfigureAwait(false);
        using (audit.BeginUnit())
        {
            var row = await LockRowAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                return SettleResult.Done;
            }

            if (string.Equals(row.State, "canceled", StringComparison.Ordinal))
            {
                return await SettleCanceledAsync(scope, orgId, row, cancellationToken).ConfigureAwait(false);
            }

            if (!string.Equals(row.State, "running", StringComparison.Ordinal))
            {
                return SettleResult.Done;
            }

            var lost = await RecordClaimAsync(orgId, row, claim, cancellationToken).ConfigureAwait(false);
            var call = await gateway.FindCallAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
            var terminal = GenerationRunMapping.WithCall(
                GenerationRunMapping.FromFailureToken(failureToken), call, generationId);
            if (await FinishWithAuditAsync(scope, orgId, row, terminal, "[]", 0, cancellationToken).ConfigureAwait(false))
            {
                EvidgateTelemetry.RecordInjectionEventsLost(lost);
            }

            return call.Pending ? SettleResult.Deferred : SettleResult.Done;
        }
    }

    // Writes the call id and consumed cost onto a finished row that ended with its cost unknown. A canceled row also
    // gets the one audit entry its late call earns; a failed row already has its entry.
    private async Task RecordLateAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        AuthoringLlmCallRecord call,
        CancellationToken cancellationToken)
    {
        var callId = row.AiRunId ?? (call.Exists ? row.Id : (Guid?)null);
        var affected = await db.ExecuteAsync(
            AuthoringGenerationSql.RecordLateCall,
            new { org_id = orgId, id = row.Id, ai_run_id = callId, cost_micro = call.ConsumedMicro },
            cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            return;
        }

        var terminal = new GenerationTerminal(
            "canceled", "canceled", GenerationRunMapping.GenerateStage, null, false, call.ConsumedMicro, callId);
        if (string.Equals(row.State, "canceled", StringComparison.Ordinal))
        {
            using var settingsRef = ParseOrNull(row.AiSettingsRef);
            using var profileRef = ParseOrNull(row.RoleProfileRef);
            RecordAudit(row, terminal, 0, settingsRef, profileRef);
            await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }
}
