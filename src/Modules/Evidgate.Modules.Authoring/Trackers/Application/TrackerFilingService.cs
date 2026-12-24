using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>A filing as it stands after one request, or why the request was refused.</summary>
/// <param name="Result">The stored filing, or the refusal.</param>
/// <param name="RetryAfterSeconds">For a refusal the caller may repeat.</param>
/// <param name="AlreadyFiled">True unless the reservation made under this Idempotency-Key created the filing.</param>
internal sealed record TrackerFilingOutcome(
    Result<TrackerIssueOperation> Result, int? RetryAfterSeconds = null, bool AlreadyFiled = false);

/// <summary>
/// Drives one filing as far as it can go: provider calls happen here, between units of work, never inside one. A create
/// is sent only after its dispatch claim committed; whatever cannot be proven is left unknown and only looked up.
/// </summary>
internal sealed class TrackerFilingService(
    IMediator mediator,
    ITrackerTokenSource tokens,
    TrackerFilingPlanner planner,
    IRequestTenantContextAccessor tenant,
    IRequestPrincipalAccessor principals,
    TimeProvider clock)
{
    public async Task<TrackerFilingOutcome> FileAsync(
        ReserveTrackerIssueCommand command, ITrackerFilingBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(budget);

        var lookup = await mediator.Send(
            new FindTrackerFilingQuery(command.ProjectId, command.ConnectionId, command.Source), cancellationToken)
            .ConfigureAwait(false);
        if (!lookup.IsSuccess)
        {
            return Refused(lookup.Error!);
        }

        var operationId = lookup.Value.OperationId;
        var alreadyFiled = operationId is not null;
        if (operationId is null)
        {
            // Only a new filing counts against the budget: looking at or finishing one stays possible at the limit.
            var taken = await budget.AcquireAsync(principals.Current!.UserId!.Value, cancellationToken).ConfigureAwait(false);
            if (taken is not { Allowed: true })
            {
                return OverBudget(taken);
            }

            var reserved = await mediator.Send(command, cancellationToken).ConfigureAwait(false);
            if (!reserved.IsSuccess)
            {
                return Refused(reserved.Error!);
            }

            operationId = reserved.Value.OperationId!.Value;
            alreadyFiled = reserved.Value.LostRace;
        }
        else if (await RetryOverBudgetAsync(command.ProjectId, operationId.Value, budget, cancellationToken)
            .ConfigureAwait(false) is { } over)
        {
            return over;
        }

        var error = await AdvanceAsync(command.ProjectId, operationId.Value, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            return Refused(error);
        }

        var view = await ReadAsync(command.ProjectId, operationId.Value, cancellationToken).ConfigureAwait(false);
        return view.IsSuccess
            ? new TrackerFilingOutcome(Result.Success(view.Value.Operation), AlreadyFiled: alreadyFiled)
            : Refused(view.Error!);
    }

    private static TrackerFilingOutcome Refused(Error error) => new(Result.Failure<TrackerIssueOperation>(error));

    private static TrackerFilingOutcome OverBudget(TrackerFilingBudgetDecision? taken) => taken is { } decision
        ? new TrackerFilingOutcome(
            Result.Failure<TrackerIssueOperation>(new Error(
                ApiErrorCode.RateLimited, "too many issues filed; retry later", 429, Retryable: true)),
            decision.RetryAfterSeconds)
        : new TrackerFilingOutcome(
            Result.Failure<TrackerIssueOperation>(new Error(
                ApiErrorCode.Unavailable, "the service cannot answer right now; retry shortly", 503, Retryable: true)),
            1);

    // A repeat that would look the issue up or link it spends the tracker's quota, so it is bounded too.
    private async Task<TrackerFilingOutcome?> RetryOverBudgetAsync(
        Guid projectId, Guid operationId, ITrackerFilingBudget budget, CancellationToken cancellationToken)
    {
        var view = await ReadAsync(projectId, operationId, cancellationToken).ConfigureAwait(false);
        if (!view.IsSuccess || !view.Value.CanWrite
            || view.Value.Operation.StateAt(clock.GetUtcNow()) is not (TrackerIssueStates.Unknown
                or TrackerIssueStates.Created or TrackerIssueStates.LinkFailed))
        {
            return null;
        }

        var taken = await budget.AcquireRetryAsync(principals.Current!.UserId!.Value, cancellationToken).ConfigureAwait(false);
        return taken is { Allowed: true } ? null : OverBudget(taken);
    }

    private async Task<Error?> AdvanceAsync(Guid projectId, Guid operationId, CancellationToken cancellationToken)
    {
        var view = await ReadAsync(projectId, operationId, cancellationToken).ConfigureAwait(false);
        if (!view.IsSuccess)
        {
            return view.Error;
        }

        var operation = view.Value.Operation;
        switch (operation.StateAt(clock.GetUtcNow()))
        {
            case TrackerIssueStates.Reserved when operation.DispatchedAt is null:
                return await DispatchAsync(operation, cancellationToken).ConfigureAwait(false);

            case TrackerIssueStates.Unknown:
                if (operation.State == TrackerIssueStates.Reserved)
                {
                    await MoveAsync(operation, TrackerIssueStates.Unknown, cancellationToken).ConfigureAwait(false);
                }

                if (view.Value.CanWrite)
                {
                    await ReconcileAsync(operation, cancellationToken).ConfigureAwait(false);
                }

                return null;

            case TrackerIssueStates.Created or TrackerIssueStates.LinkFailed when view.Value.CanWrite:
                await LinkAsync(operation, cancellationToken).ConfigureAwait(false);
                return null;

            default:
                return null;
        }
    }

    private async Task<Error?> DispatchAsync(TrackerIssueOperation operation, CancellationToken cancellationToken)
    {
        if (await TokenAsync(operation, rejected: null, cancellationToken).ConfigureAwait(false) is not { } token)
        {
            await MoveAsync(
                operation, TrackerIssueStates.Refused, cancellationToken, TrackerIssueRefusals.TokenUnavailable, dispatched: false)
                .ConfigureAwait(false);
            return null;
        }

        var claim = await mediator.Send(new ClaimTrackerDispatchCommand(operation.ProjectId, operation.Id), cancellationToken)
            .ConfigureAwait(false);
        if (!claim.IsSuccess || claim.Value.Request is not { } request)
        {
            return claim.IsSuccess ? null : claim.Error;
        }

        // From here the caller's cancellation is ignored: an answer that arrives must be recorded.
        var answer = await planner.Writer(operation.Provider)
            .CreateAsync(token, request, CancellationToken.None)
            .ConfigureAwait(false);
        switch (answer)
        {
            case TrackerCreateAnswer.Created created:
                await StoreAsync(operation, created.Issue, CancellationToken.None).ConfigureAwait(false);
                break;

            case TrackerCreateAnswer.Refused refused:
                if (refused.Unauthorized)
                {
                    // Refreshes the grant, or records that it is gone; nothing is sent again.
                    await TokenAsync(operation, token, CancellationToken.None).ConfigureAwait(false);
                }

                await MoveAsync(
                    operation, TrackerIssueStates.Refused, CancellationToken.None, TrackerIssueRefusals.ProviderRefused,
                    dispatched: true).ConfigureAwait(false);
                break;

            default:
                await MoveAsync(operation, TrackerIssueStates.Unknown, CancellationToken.None).ConfigureAwait(false);
                break;
        }

        return null;
    }

    private async Task ReconcileAsync(TrackerIssueOperation operation, CancellationToken cancellationToken)
    {
        if (await TokenAsync(operation, rejected: null, cancellationToken).ConfigureAwait(false) is not { } token)
        {
            return;
        }

        var found = await planner.Writer(operation.Provider)
            .FindByMarkerAsync(token, operation.Target, operation.Id, operation.ClientIssueId, cancellationToken)
            .ConfigureAwait(false);
        if (found is not null)
        {
            await StoreAsync(operation, found, cancellationToken).ConfigureAwait(false);
        }
    }

    // The issue is stored first, so a lost link is retried on its own and creates nothing.
    private async Task StoreAsync(TrackerIssueOperation operation, TrackerIssueRef issue, CancellationToken cancellationToken)
    {
        await mediator.Send(new StoreTrackerIssueCommand(operation.ProjectId, operation.Id, issue), cancellationToken)
            .ConfigureAwait(false);
        var view = await ReadAsync(operation.ProjectId, operation.Id, cancellationToken).ConfigureAwait(false);
        if (view.IsSuccess && view.Value is { CanWrite: true, Operation.State: TrackerIssueStates.Created })
        {
            await LinkAsync(view.Value.Operation, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task LinkAsync(TrackerIssueOperation operation, CancellationToken cancellationToken)
    {
        if (operation.ProviderIssueId is not { } issueId
            || await TokenAsync(operation, rejected: null, cancellationToken).ConfigureAwait(false) is not { } token)
        {
            return;
        }

        var linked = await planner.Writer(operation.Provider)
            .EnsureLinkAsync(token, operation.Target, issueId, operation.EvidenceUrl, cancellationToken)
            .ConfigureAwait(false);
        var next = linked ? TrackerIssueStates.Linked : TrackerIssueStates.LinkFailed;
        if (next != operation.State)
        {
            await MoveAsync(operation, next, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string?> TokenAsync(
        TrackerIssueOperation operation, string? rejected, CancellationToken cancellationToken) =>
        await tokens
            .GetAsync(tenant.Require().OrgId, operation.ProjectId, operation.ConnectionId, rejected, cancellationToken)
            .ConfigureAwait(false) is TrackerTokenResult.Usable usable
            ? usable.AccessToken
            : null;

    private ValueTask<Result<TrackerFilingView>> ReadAsync(
        Guid projectId, Guid operationId, CancellationToken cancellationToken) =>
        mediator.Send(new ReadTrackerFilingQuery(projectId, operationId), cancellationToken);

    private async Task MoveAsync(
        TrackerIssueOperation operation,
        string to,
        CancellationToken cancellationToken,
        string? reason = null,
        bool? dispatched = null) =>
        await mediator.Send(
            new MoveTrackerFilingCommand(operation.ProjectId, operation.Id, operation.State, to, reason, dispatched),
            cancellationToken).ConfigureAwait(false);
}
