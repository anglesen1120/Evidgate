using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>The filing that already holds a connection and source, after the caller's rights were checked.</summary>
/// <param name="OperationId">The filing, or null when none holds the source.</param>
/// <param name="LostRace">True when a reservation found another caller's filing already holding the source.</param>
internal sealed record TrackerFilingLookup(Guid? OperationId, bool LostRace = false);

internal sealed record FindTrackerFilingQuery(Guid ProjectId, Guid ConnectionId, TrackerIssueSource Source)
    : IQuery<Result<TrackerFilingLookup>>;

/// <summary>What would be sent, and to which tracker.</summary>
internal sealed record TrackerFilingPreview(TrackerProvider Provider, TrackerIssueDraft Draft);

internal sealed record PreviewTrackerIssueQuery(Guid ProjectId, Guid ConnectionId, TrackerIssueSource Source)
    : IQuery<Result<TrackerFilingPreview>>;

/// <summary>A stored filing and whether its connection may still write.</summary>
internal sealed record TrackerFilingView(TrackerIssueOperation Operation, bool CanWrite);

internal sealed record ReadTrackerFilingQuery(Guid ProjectId, Guid OperationId) : IQuery<Result<TrackerFilingView>>;

/// <summary>Commits the reservation of one issue for a connection and source, before any provider call.</summary>
internal sealed record ReserveTrackerIssueCommand(
    Guid ProjectId, Guid ConnectionId, TrackerIssueSource Source, string ContentHash, string IdempotencyKey)
    : ICommand<Result<TrackerFilingLookup>>, IIdempotentCommand;

/// <summary>The one claimed dispatch, or nothing to send.</summary>
internal sealed record TrackerDispatch(TrackerIssueRequest? Request);

/// <summary>The last flag and state check, then the claim of the one create call.</summary>
internal sealed record ClaimTrackerDispatchCommand(Guid ProjectId, Guid OperationId) : ICommand<Result<TrackerDispatch>>;

/// <summary>Records an issue the provider holds: the bug item, the case link and the filing, in one unit.</summary>
internal sealed record StoreTrackerIssueCommand(Guid ProjectId, Guid OperationId, TrackerIssueRef Issue) : ICommand<Result>
{
    /// <summary>The type name only: the title is provider text.</summary>
    public override string ToString() => nameof(StoreTrackerIssueCommand);
}

/// <summary>Moves a filing that stored no new issue.</summary>
/// <param name="From">The state the caller saw.</param>
/// <param name="To">The new state.</param>
/// <param name="Reason">The refusal reason, for <c>refused</c>.</param>
/// <param name="Dispatched">Applies only when the filing's dispatch mark matches; null to not care.</param>
internal sealed record MoveTrackerFilingCommand(
    Guid ProjectId, Guid OperationId, string From, string To, string? Reason = null, bool? Dispatched = null)
    : ICommand<Result>;

internal static class TrackerFilingAudit
{
    internal static AuditObject Of(TrackerIssueOperation operation, string outcome) => new(
        "tracker_issue_operation",
        operation.Id.ToString("D", CultureInfo.InvariantCulture),
        Metadata: new Dictionary<string, string>
        {
            ["provider"] = TrackerProviders.ToWire(operation.Provider),
            ["outcome"] = outcome,
        },
        ProjectId: operation.ProjectId);
}

[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class FindTrackerFilingQueryHandler(TrackerFilingPlanner planner, ITrackerFilingStore filings)
    : IQueryHandler<FindTrackerFilingQuery, Result<TrackerFilingLookup>>
{
    public async ValueTask<Result<TrackerFilingLookup>> Handle(FindTrackerFilingQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(FindTrackerFilingQuery));

        ArgumentNullException.ThrowIfNull(query);

        var connection = await planner.ConnectionAsync(query.ProjectId, query.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (!connection.IsSuccess)
        {
            return Result.Failure<TrackerFilingLookup>(connection.Error!);
        }

        if (await planner.MayReadAsync(query.Source, cancellationToken).ConfigureAwait(false) is { } denied)
        {
            return Result.Failure<TrackerFilingLookup>(denied);
        }

        var existing = await filings
            .FindBySourceAsync(query.ProjectId, query.ConnectionId, query.Source, cancellationToken)
            .ConfigureAwait(false);
        return Result.Success(new TrackerFilingLookup(existing?.Id));
    }
}

[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class PreviewTrackerIssueQueryHandler(TrackerFilingPlanner planner)
    : IQueryHandler<PreviewTrackerIssueQuery, Result<TrackerFilingPreview>>
{
    public async ValueTask<Result<TrackerFilingPreview>> Handle(PreviewTrackerIssueQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(PreviewTrackerIssueQuery));

        ArgumentNullException.ThrowIfNull(query);

        var connection = await planner.ConnectionAsync(query.ProjectId, query.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (!connection.IsSuccess)
        {
            return Result.Failure<TrackerFilingPreview>(connection.Error!);
        }

        if (await planner.MayReadAsync(query.Source, cancellationToken).ConfigureAwait(false) is { } denied)
        {
            return Result.Failure<TrackerFilingPreview>(denied);
        }

        var plan = await planner.PlanAsync(connection.Value, query.Source, cancellationToken).ConfigureAwait(false);
        return plan.IsSuccess
            ? Result.Success(new TrackerFilingPreview(connection.Value.Provider, plan.Value.Draft))
            : Result.Failure<TrackerFilingPreview>(plan.Error!);
    }
}

[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class ReadTrackerFilingQueryHandler(
    TrackerFilingPlanner planner,
    ITrackerFilingStore filings,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant)
    : IQueryHandler<ReadTrackerFilingQuery, Result<TrackerFilingView>>
{
    public async ValueTask<Result<TrackerFilingView>> Handle(ReadTrackerFilingQuery query, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ReadTrackerFilingQuery));

        ArgumentNullException.ThrowIfNull(query);

        if (AuthoringRules.Project(query.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerFilingView>(scopeError);
        }

        var operation = await filings.FindAsync(query.ProjectId, query.OperationId, cancellationToken).ConfigureAwait(false);
        if (operation is null)
        {
            return Result.Failure<TrackerFilingView>(TrackerFilingErrors.OperationNotFound);
        }

        if (await planner.MayReadAsync(operation.Source, cancellationToken).ConfigureAwait(false) is { } denied)
        {
            return Result.Failure<TrackerFilingView>(denied);
        }

        var connection = await planner
            .ConnectionAsync(query.ProjectId, operation.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        return Result.Success(new TrackerFilingView(
            operation,
            connection.IsSuccess && connection.Value is { State: TrackerConnectionState.Active, CreateIssueEnabled: true }));
    }
}

[AuditedAction("tracker.issue.reserve")]
[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class ReserveTrackerIssueCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    TrackerFilingPlanner planner,
    ITrackerFilingStore filings,
    TimeProvider clock,
    IAuditTrail audit) : ICommandHandler<ReserveTrackerIssueCommand, Result<TrackerFilingLookup>>
{
    public async ValueTask<Result<TrackerFilingLookup>> Handle(
        ReserveTrackerIssueCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ReserveTrackerIssueCommand));

        ArgumentNullException.ThrowIfNull(command);

        var connection = await planner.ConnectionAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (!connection.IsSuccess)
        {
            return Result.Failure<TrackerFilingLookup>(connection.Error!);
        }

        if (await planner.MayReadAsync(command.Source, cancellationToken).ConfigureAwait(false) is { } denied)
        {
            return Result.Failure<TrackerFilingLookup>(denied);
        }

        var plan = await planner.PlanAsync(connection.Value, command.Source, cancellationToken).ConfigureAwait(false);
        if (!plan.IsSuccess)
        {
            return Result.Failure<TrackerFilingLookup>(plan.Error!);
        }

        if (!string.Equals(plan.Value.Draft.ContentHash, command.ContentHash, StringComparison.Ordinal))
        {
            return Result.Failure<TrackerFilingLookup>(TrackerFilingErrors.PreviewChanged);
        }

        var membership = await AuthoringRequestScope
            .ActorMembershipAsync(db, scopes.Require().OrgId, principals, cancellationToken)
            .ConfigureAwait(false);
        if (membership is not { } membershipId)
        {
            return Result.Failure<TrackerFilingLookup>(Error.Forbidden("the caller has no active membership"));
        }

        var operation = NewOperation(command, connection.Value, plan.Value, membershipId);
        if (await filings.TryReserveAsync(operation, cancellationToken).ConfigureAwait(false))
        {
            audit.Describe(TrackerFilingAudit.Of(operation, "reserved"));
            return Result.Success(new TrackerFilingLookup(operation.Id));
        }

        // Another caller holds the source: everyone gets that one filing.
        var holder = await filings
            .FindBySourceAsync(command.ProjectId, command.ConnectionId, command.Source, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("the filing that holds the source was not found");
        audit.Describe(TrackerFilingAudit.Of(holder, "already_reserved"));
        return Result.Success(new TrackerFilingLookup(holder.Id, LostRace: true));
    }

    private TrackerIssueOperation NewOperation(
        ReserveTrackerIssueCommand command, TrackerConnectionView connection, TrackerFilingPlan plan, Guid membershipId) =>
        new(
            Guid.CreateVersion7(),
            command.ProjectId,
            connection.Id,
            connection.Provider,
            command.Source,
            plan.Facts.ManualTestCaseId,
            plan.Facts.TestCaseId,
            Guid.NewGuid(),
            plan.Target,
            membershipId,
            plan.Draft.ContentHash,
            plan.Draft.EvidenceUrl,
            TrackerIssueStates.Reserved,
            RefusalReason: null,
            clock.GetUtcNow(),
            DispatchedAt: null,
            ProviderIssueId: null,
            IssueKey: null,
            TrackerItemId: null);
}

[AuditedAction("tracker.issue.dispatch")]
[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class ClaimTrackerDispatchCommandHandler(
    TrackerFilingPlanner planner,
    ITrackerFilingStore filings,
    TimeProvider clock,
    IAuditTrail audit) : ICommandHandler<ClaimTrackerDispatchCommand, Result<TrackerDispatch>>
{
    private static readonly Result<TrackerDispatch> Nothing = Result.Success(new TrackerDispatch(null));

    public async ValueTask<Result<TrackerDispatch>> Handle(
        ClaimTrackerDispatchCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(ClaimTrackerDispatchCommand));

        ArgumentNullException.ThrowIfNull(command);

        var operation = await filings.LockAsync(command.ProjectId, command.OperationId, cancellationToken).ConfigureAwait(false);
        if (operation is null)
        {
            return Result.Failure<TrackerDispatch>(TrackerFilingErrors.OperationNotFound);
        }

        if (await planner.MayReadAsync(operation.Source, cancellationToken).ConfigureAwait(false) is { } denied)
        {
            return Result.Failure<TrackerDispatch>(denied);
        }

        var now = clock.GetUtcNow();
        if (operation.StateAt(now) != TrackerIssueStates.Reserved || operation.DispatchedAt is not null)
        {
            audit.Suppress();
            return Nothing;
        }

        // The refusal is a success of this command: it must commit, so the source is free again.
        var (request, refusal) = await RequestAsync(operation, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            await filings.SetStateAsync(
                operation.ProjectId, operation.Id, TrackerIssueStates.Reserved, TrackerIssueStates.Refused, refusal,
                cancellationToken).ConfigureAwait(false);
            audit.Describe(TrackerFilingAudit.Of(operation, refusal!));
            return Nothing;
        }

        if (!await filings.TryMarkDispatchedAsync(operation.ProjectId, operation.Id, now, cancellationToken).ConfigureAwait(false))
        {
            audit.Suppress();
            return Nothing;
        }

        audit.Describe(TrackerFilingAudit.Of(operation, "dispatched"));
        return Result.Success(new TrackerDispatch(request));
    }

    // The share lock holds a withdrawal back until the dispatch mark commits; whatever it saw, nothing else is sent.
    private async ValueTask<(TrackerIssueRequest? Request, string? Refusal)> RequestAsync(
        TrackerIssueOperation operation, CancellationToken cancellationToken)
    {
        var write = await filings
            .LockWriteStateAsync(operation.ProjectId, operation.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        var connection = await planner
            .ConnectionAsync(operation.ProjectId, operation.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        if (write is not { CanFile: true } || !connection.IsSuccess)
        {
            return (null, TrackerIssueRefusals.WriteDisabled);
        }

        var plan = await planner.PlanAsync(connection.Value, operation.Source, cancellationToken).ConfigureAwait(false);
        if (!plan.IsSuccess)
        {
            var reason = plan.Error == TrackerFilingErrors.SourceNotFailed || plan.Error == TrackerFilingErrors.SourceSuperseded
                ? TrackerIssueRefusals.SourceNotFailed
                : TrackerIssueRefusals.PreviewChanged;
            return (null, reason);
        }

        return string.Equals(plan.Value.Draft.ContentHash, operation.ContentHash, StringComparison.Ordinal)
            ? (new TrackerIssueRequest(operation.Id, operation.ClientIssueId, operation.Target, plan.Value.Draft), null)
            : (null, TrackerIssueRefusals.PreviewChanged);
    }
}

// The one audit row of a filed issue: a filing is stored as created once.
[AuditedAction("tracker.issue.created")]
[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class StoreTrackerIssueCommandHandler(ITrackerFilingStore filings, IAuditTrail audit)
    : ICommandHandler<StoreTrackerIssueCommand, Result>
{
    public async ValueTask<Result> Handle(StoreTrackerIssueCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(StoreTrackerIssueCommand));

        ArgumentNullException.ThrowIfNull(command);

        var operation = await filings.LockAsync(command.ProjectId, command.OperationId, cancellationToken).ConfigureAwait(false);
        if (operation is not { State: TrackerIssueStates.Reserved or TrackerIssueStates.Unknown })
        {
            audit.Suppress();
            return Result.Success();
        }

        await filings.StoreCreatedAsync(operation, command.Issue, cancellationToken).ConfigureAwait(false);
        audit.Describe(TrackerFilingAudit.Of(operation, TrackerIssueStates.Created));
        return Result.Success();
    }
}

[AuditedAction("tracker.issue.update")]
[Permission(Permissions.Tracker.CreateIssue)]
internal sealed class MoveTrackerFilingCommandHandler(ITrackerFilingStore filings, IAuditTrail audit)
    : ICommandHandler<MoveTrackerFilingCommand, Result>
{
    public async ValueTask<Result> Handle(MoveTrackerFilingCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(MoveTrackerFilingCommand));

        ArgumentNullException.ThrowIfNull(command);

        var operation = await filings.LockAsync(command.ProjectId, command.OperationId, cancellationToken).ConfigureAwait(false);

        // A proven refusal outranks the time bound: another caller may have stored `unknown` while the provider answered.
        var from = command.To == TrackerIssueStates.Refused && command.Dispatched == true
            && operation?.State == TrackerIssueStates.Unknown
                ? TrackerIssueStates.Unknown
                : command.From;
        if (operation is null
            || operation.State != from
            || (command.Dispatched is { } dispatched && dispatched != operation.DispatchedAt is not null))
        {
            audit.Suppress();
            return Result.Success();
        }

        await filings
            .SetStateAsync(command.ProjectId, command.OperationId, from, command.To, command.Reason, cancellationToken)
            .ConfigureAwait(false);
        audit.Describe(TrackerFilingAudit.Of(operation, command.Reason ?? command.To));
        return Result.Success();
    }
}
