using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Contracts;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// Runs one queued generation: claims it in its first transaction, places exactly one call with no tenant scope open,
/// then settles the row and its drafts in a second transaction. A live lease defers the task instead of calling twice.
/// </summary>
internal sealed class GenerationRunJob(
    GenerationRunStore store,
    IAuthoringLlmGateway gateway)
{
    private static readonly TimeSpan DeferDelay = TimeSpan.FromMinutes(1);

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
        await store
            .SettleAsync(orgId, work.Row.ProjectId, generationId, reply, failureToken, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<(AuthoringLlmReply? Reply, string? FailureToken)> PlaceCallAsync(
        Guid orgId,
        RunWork work,
        CancellationToken cancellationToken)
    {
        var envelope = GenerationEnvelopeBuilder.Build(
            work.IntakeId,
            work.RequirementText,
            work.SettingsJson,
            work.ProfileJson,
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
