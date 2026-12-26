using Evidgate.BuildingBlocks.Contracts.Validation;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.Modules.Authoring.Application.Generation;
using Evidgate.Modules.Healing.Contracts;
using Npgsql;

namespace Evidgate.Modules.Authoring.Infrastructure.Generation;

/// <summary>
/// Runs one queued generation: claims it in its first transaction, places at most one call with no tenant scope open
/// (none when a stored answer serves it), then settles the row and its drafts in a second transaction. A live lease
/// defers the task instead of calling twice.
/// </summary>
internal sealed class GenerationRunJob(
    GenerationRunStore store,
    IAuthoringLlmGateway gateway,
    GenerationRouting routing,
    Lazy<ContractSchemaSet> schemas)
{
    private const int SettleAttempts = 3;

    private static readonly TimeSpan DeferDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SettleBudget = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SettleRetryDelay = TimeSpan.FromSeconds(1);

    private const string SettlementFailedCode = "settlement_failed";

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
        var answer = work.CachedContent is { } cached
            ? new RunAnswer(null, null, cached)
            : await PlaceCallAsync(orgId, generationId, work, cancellationToken).ConfigureAwait(false);

        // Settlement judges and stores a result text against the facts that were sent, not against a second read.
        await SettleAsync(orgId, work.Row.ProjectId, generationId, answer with { Sent = work.Source }).ConfigureAwait(false);
    }

    // A paid answer exists only in memory and its credit is spent, so the write does not follow the task's token and
    // is retried on contention. It is safe to repeat: only a running row is settled. A settlement that still faults
    // ends the paid run as failed at once, with the ledger's figures.
    private async Task SettleAsync(Guid orgId, Guid projectId, Guid generationId, RunAnswer answer)
    {
        using var budget = new CancellationTokenSource(SettleBudget);
        var attempt = 0;
        try
        {
            while (true)
            {
                attempt++;
                SettleResult result;
                try
                {
                    result = await store
                        .SettleAsync(orgId, projectId, generationId, answer, attempt == SettleAttempts, budget.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (attempt < SettleAttempts
                    && exception is AuditBusyException or NpgsqlException { IsTransient: true })
                {
                    result = SettleResult.Retry;
                }

                if (result == SettleResult.Done)
                {
                    return;
                }

                if (result == SettleResult.Deferred)
                {
                    throw new TaskDeferredException(DeferDelay);
                }

                await Task.Delay(SettleRetryDelay, budget.Token).ConfigureAwait(false);
            }
        }
        catch (TaskDeferredException)
        {
            throw;
        }
        catch (Exception)
        {
            var outcome = await store
                .FailSettledAsync(orgId, projectId, generationId, SettlementFailedCode, answer.Claim, CancellationToken.None)
                .ConfigureAwait(false);
            if (outcome == SettleResult.Deferred)
            {
                throw new TaskDeferredException(DeferDelay);
            }
        }
    }

    private async Task<RunAnswer> PlaceCallAsync(
        Guid orgId,
        Guid generationId,
        RunWork work,
        CancellationToken cancellationToken)
    {
        InjectionSignal? claim = null;

        // The generation id is the call id, so a call whose answer is lost can still be found in the ledger.
        var call = new AuthoringLlmCall(
            work.Row.ProjectId,
            work.Row.Model,
            work.Row.PromptVersion,
            work.Spec.Instructions,
            work.Envelope.Inputs,
            work.Spec.Schema)
        {
            CallId = generationId,
            MaxOutputTokens = routing.MaxOutputTokens(work.Spec),
            // Judged before settlement, so an answer this run would refuse is not charged to the organization.
            Accepts = content => GenerationOutput.Parse(
                work.Spec,
                schemas.Value,
                content,
                work.Source.ChecklistItemIds,
                work.Source.Targets,
                work.Criteria,
                work.Source.Records) is not null,
            OnRefused = content => claim ??= InjectionDetector.ScanRefusedAnswer(content),
        };

        try
        {
            var reply = await gateway.InvokeAsync(orgId, call, cancellationToken).ConfigureAwait(false);
            return new RunAnswer(reply, null, null) { Claim = claim };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // The token is fixed: exception messages could carry tenant data and are never logged or stored.
            return new RunAnswer(null, "llm_call_failed", null) { Claim = claim };
        }
    }
}
