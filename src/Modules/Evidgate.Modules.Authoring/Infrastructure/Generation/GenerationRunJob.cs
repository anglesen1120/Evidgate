using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// Runs one queued generation: claims it in its first transaction, places exactly one call with no tenant scope open,
/// then settles the row and its drafts in a second transaction. A live lease defers the task instead of calling twice.
/// </summary>
internal sealed class GenerationRunJob(
    GenerationRunStore store,
    IAuthoringLlmGateway gateway)
{
    private const int SettleAttempts = 3;

    private static readonly TimeSpan DeferDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SettleBudget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SettleRetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>Executes the generation named by the task envelope.</summary>
    /// <param name="generationId">The generation row.</param>
    /// <param name="orgId">The organization from the task envelope.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task RunAsync(Guid generationId, Guid orgId, CancellationToken cancellationToken)
    {
        var claim = await store.ClaimAsync(orgId, generationId, cancellationToken).ConfigureAwait(false);
        if (claim.Kind == RunClaimKind.Nothing)
        {
            return;
        }

        if (claim.Kind == RunClaimKind.Deferred)
        {
            throw new TaskDeferredException(DeferDelay);
        }

        var work = claim.Work!;
        var (reply, failureToken) = await PlaceCallAsync(orgId, work, cancellationToken).ConfigureAwait(false);
        await SettleAsync(orgId, work.Row.ProjectId, generationId, reply, failureToken).ConfigureAwait(false);
    }

    // The answer exists only in memory and its credit is spent, so the write does not follow the task's token and
    // is retried on contention. It is safe to repeat: only a running row is settled.
    private async Task SettleAsync(Guid orgId, Guid projectId, Guid generationId, AuthoringLlmReply? reply, string? failureToken)
    {
        using var budget = new CancellationTokenSource(SettleBudget);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (await store
                    .SettleAsync(orgId, projectId, generationId, reply, failureToken, attempt == SettleAttempts, budget.Token)
                    .ConfigureAwait(false))
                {
                    return;
                }
            }
            catch (Exception exception) when (attempt < SettleAttempts
                && exception is AuditBusyException or NpgsqlException { IsTransient: true })
            {
            }

            await Task.Delay(SettleRetryDelay, budget.Token).ConfigureAwait(false);
        }
    }

    private async Task<(AuthoringLlmReply? Reply, string? FailureToken)> PlaceCallAsync(
        Guid orgId,
        RunWork work,
        CancellationToken cancellationToken)
    {
        var envelope = GenerationEnvelopeBuilder.Build(
            work.IntakeId,
            work.RequirementText,
            work.SettingsText,
            work.ProfileText,
            work.NodeTitle);
        if (!GenerationEnvelopeBuilder.Fits(envelope))
        {
            return (null, "input_too_large");
        }

        var call = new AuthoringLlmCall(
            work.Row.ProjectId,
            work.Row.Model,
            work.Row.PromptVersion,
            GenerationRunTask.ChecklistInstructions,
            envelope.Inputs,
            AuthoringOutputSchema.ChecklistV1);

        try
        {
            return (await gateway.InvokeAsync(orgId, call, cancellationToken).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The token is fixed: exception messages could carry tenant data and are never logged or stored.
            return (null, "llm_call_failed");
        }
    }
}
