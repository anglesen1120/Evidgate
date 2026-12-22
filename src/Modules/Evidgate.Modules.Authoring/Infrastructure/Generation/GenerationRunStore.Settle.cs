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
    /// A canceled row accepts only the call id and cost that were still in flight, once.
    /// </summary>
    /// <param name="orgId">The organization from the task envelope.</param>
    /// <param name="projectId">The project of the stored row.</param>
    /// <param name="generationId">The generation row.</param>
    /// <param name="reply">The gateway reply, or null when the call threw.</param>
    /// <param name="failureToken">The short failure token when the call threw or the envelope was refused.</param>
    /// <param name="lastAttempt">True when a contended draft write must end the row instead of being retried.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>False when the draft write was contended and nothing was written.</returns>
    internal async Task<bool> SettleAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        AuthoringLlmReply? reply,
        string? failureToken,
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
                    return true;
                }

                if (string.Equals(row.State, "canceled", StringComparison.Ordinal))
                {
                    await SettleCanceledAsync(scope, orgId, row, reply, cancellationToken).ConfigureAwait(false);
                    return true;
                }

                if (!string.Equals(row.State, "running", StringComparison.Ordinal))
                {
                    return true;
                }

                var plan = await DecideAsync(orgId, projectId, row, reply, failureToken, cancellationToken).ConfigureAwait(false);
                if (plan.Rollback)
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                    disposed = true;
                    if (plan.Retryable && !lastAttempt)
                    {
                        return false;
                    }

                    await FinishRolledBackAsync(orgId, projectId, generationId, plan, reply, cancellationToken).ConfigureAwait(false);
                    return true;
                }

                await FinishWithAuditAsync(scope, orgId, row, plan.Terminal, plan.OutputRefsJson, plan.DraftCount, cancellationToken)
                    .ConfigureAwait(false);
                return true;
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

    private async Task SettleCanceledAsync(
        ITenantScope scope,
        Guid orgId,
        AuthoringGenerationSql.RunRow row,
        AuthoringLlmReply? reply,
        CancellationToken cancellationToken)
    {
        if (reply?.CallId is not { } callId)
        {
            return;
        }

        var affected = await db.ExecuteAsync(
            AuthoringGenerationSql.RecordLateCall,
            new { org_id = orgId, id = row.Id, ai_run_id = callId, cost_micro = reply.CostMicro },
            cancellationToken).ConfigureAwait(false);
        if (affected != 1)
        {
            return;
        }

        var terminal = new GenerationTerminal(
            "canceled", "canceled", GenerationRunMapping.GenerateStage, null, false, reply.CostMicro, callId);
        using var settingsRef = ParseOrNull(row.AiSettingsRef);
        using var profileRef = ParseOrNull(row.RoleProfileRef);
        RecordAudit(row, terminal, 0, settingsRef, profileRef);
        await audit.FlushAsync(orgId, db, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SettlePlan> DecideAsync(
        Guid orgId,
        Guid projectId,
        AuthoringGenerationSql.RunRow row,
        AuthoringLlmReply? reply,
        string? failureToken,
        CancellationToken cancellationToken)
    {
        if (failureToken is not null)
        {
            return Plain(GenerationRunMapping.FromFailureToken(failureToken));
        }

        if (reply is null)
        {
            return Plain(new GenerationTerminal(
                "failed", "error", GenerationRunMapping.GenerateStage, "llm_call_error", true, 0, null));
        }

        if (reply.Refusal is not null)
        {
            return Plain(GenerationRunMapping.FromRefusal(reply));
        }

        if (!string.Equals(reply.Status, HealingLlmStatuses.Ok, StringComparison.Ordinal))
        {
            return Plain(GenerationRunMapping.FromStatus(reply));
        }

        if (await gateway.CheckAccessAsync(projectId, cancellationToken).ConfigureAwait(false) is { } access)
        {
            return Plain(GenerationRunMapping.FromPostCallAccess(access, reply));
        }

        if (reply.CallId is not { } callId)
        {
            return Plain(GenerationRunMapping.FromValidationFailure(
                "llm_call_missing", GenerationRunMapping.ValidateStage, reply));
        }

        var criteria = await ReadCriteriaAsync(orgId, projectId, row.AiSettingsRef, cancellationToken).ConfigureAwait(false);
        if (criteria is null)
        {
            return Plain(GenerationRunMapping.FromValidationFailure(
                "input_unavailable", GenerationRunMapping.ValidateStage, reply));
        }

        var items = ChecklistGenerationOutput.Parse(schemas.Value, reply.Content, criteria);
        if (items is null)
        {
            return Plain(new GenerationTerminal(
                "failed", "llm_schema_violation", GenerationRunMapping.ValidateStage, "llm_schema_violation",
                false, reply.CostMicro, callId));
        }

        var written = await WriteDraftsAsync(orgId, projectId, row, items, callId, cancellationToken).ConfigureAwait(false);
        if (!written.Ok)
        {
            return new SettlePlan(
                new GenerationTerminal(
                    "failed", "error", GenerationRunMapping.ValidateStage, written.FailureCode, written.Retryable,
                    reply.CostMicro, callId),
                "[]",
                0,
                Rollback: true,
                written.FailureCode,
                written.Retryable);
        }

        return new SettlePlan(
            GenerationRunMapping.Succeeded(callId, reply.CostMicro),
            written.OutputRefsJson,
            items.Count,
            Rollback: false,
            string.Empty,
            false);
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

    private async Task FinishRolledBackAsync(
        Guid orgId,
        Guid projectId,
        Guid generationId,
        SettlePlan plan,
        AuthoringLlmReply? reply,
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
                await SettleCanceledAsync(scope, orgId, row, reply, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (row is null || !string.Equals(row.State, "running", StringComparison.Ordinal))
            {
                return;
            }

            var terminal = plan.Terminal with { CostMicro = reply?.CostMicro ?? 0, AiRunId = reply?.CallId };
            await FinishWithAuditAsync(scope, orgId, row, terminal, "[]", 0, cancellationToken).ConfigureAwait(false);
        }
    }
}
