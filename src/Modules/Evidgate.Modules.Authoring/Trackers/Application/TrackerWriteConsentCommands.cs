using System.Globalization;
using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Messaging;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Application;
using Evidgate.Modules.Authoring.Application.Commands;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;
using Microsoft.AspNetCore.Http;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// Starts the separate consent that lets one connection create issues
/// (<c>POST …/tracker-connections/{c}/write-consent</c>). Nothing about the connection changes until it completes.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ConnectionId">The connection from the route.</param>
internal sealed record AuthorizeTrackerWriteCommand(Guid ProjectId, Guid ConnectionId)
    : ICommand<Result<TrackerAuthorizeResponse>>;

/// <summary>Stores a granted write consent once the grant was proven to reach the same site or workspace.</summary>
/// <param name="Consent">The consumed write consent.</param>
/// <param name="Token">The write grant.</param>
/// <param name="CurrentWorkspaces">The sites or workspaces the stored read grant reaches.</param>
/// <param name="GrantedWorkspaces">The sites or workspaces the new write grant reaches.</param>
internal sealed record EnableTrackerWriteCommand(
    PendingConsent Consent,
    TrackerToken Token,
    IReadOnlyList<string> CurrentWorkspaces,
    IReadOnlyList<string> GrantedWorkspaces) : ICommand<Result<TrackerConnectionDto>>
{
    /// <summary>The type name only: a printed command must never carry a token.</summary>
    public override string ToString() => nameof(EnableTrackerWriteCommand);
}

/// <summary>
/// Turns issue creation off and erases the write-capable credential
/// (<c>DELETE …/tracker-connections/{c}/write-consent</c>); the connection then needs authorisation again.
/// </summary>
/// <param name="ProjectId">The project from the route.</param>
/// <param name="ConnectionId">The connection from the route.</param>
/// <param name="IdempotencyKey">The client's <c>Idempotency-Key</c>.</param>
internal sealed record WithdrawTrackerWriteCommand(Guid ProjectId, Guid ConnectionId, string IdempotencyKey)
    : ICommand<Result>, IIdempotentCommand;

/// <summary>The audit line of a change to one connection's write grant.</summary>
internal static class TrackerWriteAudit
{
    internal static AuditObject Of(Guid projectId, Guid connectionId, TrackerProvider provider, string outcome) => new(
        "tracker_connection",
        connectionId.ToString("D", CultureInfo.InvariantCulture),
        Metadata: new Dictionary<string, string>
        {
            ["provider"] = TrackerProviders.ToWire(provider),
            ["outcome"] = outcome,
        },
        ProjectId: projectId);
}

/// <summary>Handler of <see cref="AuthorizeTrackerWriteCommand"/>.</summary>
[AuditedAction("tracker.connection.write_authorize")]
[Permission(Permissions.Project.Write)]
internal sealed class AuthorizeTrackerWriteCommandHandler(
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore store,
    ITrackerProviderClient provider,
    TimeProvider clock,
    IAuditTrail audit) : ICommandHandler<AuthorizeTrackerWriteCommand, Result<TrackerAuthorizeResponse>>
{
    /// <inheritdoc />
    public async ValueTask<Result<TrackerAuthorizeResponse>> Handle(
        AuthorizeTrackerWriteCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(AuthorizeTrackerWriteCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerAuthorizeResponse>(scopeError);
        }

        if (principals.Current?.UserId is not { } userId)
        {
            return Result.Failure<TrackerAuthorizeResponse>(Error.Forbidden("a write consent is given by a signed-in member"));
        }

        // RLS and the project filter make another tenant's or project's connection read as absent.
        var connection = await store.FindAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            return Result.Failure<TrackerAuthorizeResponse>(TrackerErrors.ConnectionNotFound);
        }

        if (!provider.IsConfigured(connection.Provider))
        {
            return Result.Failure<TrackerAuthorizeResponse>(Error.Conflict(
                ApiErrorCode.TrackerProviderUnavailable,
                "this deployment has no OAuth client for that tracker"));
        }

        if (connection.State != TrackerConnectionState.Active)
        {
            return Result.Failure<TrackerAuthorizeResponse>(TrackerErrors.ReauthRequired);
        }

        var orgId = scopes.Require().OrgId;
        var state = TrackerState.New(orgId);
        var verifier = connection.Provider == TrackerProvider.Linear ? TrackerState.NewVerifier() : null;
        var consent = new PendingConsent(
            orgId, command.ProjectId, userId, connection.Provider, provider.RedirectUri(connection.Provider), verifier,
            WriteConnectionId: connection.Id);
        var saved = await store.SaveConsentAsync(
            TrackerState.Hash(state), consent, AuthorizeTrackerConnectionCommandHandler.ConsentLifetime, cancellationToken)
            .ConfigureAwait(false);
        if (!saved)
        {
            return Result.Failure<TrackerAuthorizeResponse>(AuthorizeTrackerConnectionCommandHandler.TooManyConsents);
        }

        audit.Describe(TrackerWriteAudit.Of(command.ProjectId, connection.Id, connection.Provider, "consent_started"));

        return Result.Success(new TrackerAuthorizeResponse(
            provider.Authorize(connection.Provider, state, verifier, write: true),
            clock.GetUtcNow().Add(AuthorizeTrackerConnectionCommandHandler.ConsentLifetime)));
    }
}

/// <summary>Handler of <see cref="EnableTrackerWriteCommand"/>.</summary>
[AuditedAction("tracker.connection.write_enable")]
[Permission(Permissions.Project.Write)]
internal sealed class EnableTrackerWriteCommandHandler(
    ITenantDb db,
    ITenantScopeAccessor scopes,
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerWriteStore store,
    IAuditTrail audit) : ICommandHandler<EnableTrackerWriteCommand, Result<TrackerConnectionDto>>
{
    private static readonly Error OtherWorkspace = new(
        ApiErrorCode.TrackerExchangeFailed,
        "the consent was for another site or workspace; nothing changed",
        400);

    /// <inheritdoc />
    public async ValueTask<Result<TrackerConnectionDto>> Handle(
        EnableTrackerWriteCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(EnableTrackerWriteCommand));

        ArgumentNullException.ThrowIfNull(command);

        var consent = command.Consent;
        var orgId = scopes.Require().OrgId;
        if (principals.Current?.UserId != consent.UserId || consent.OrgId != orgId
            || consent.WriteConnectionId is not { } connectionId)
        {
            return Result.Failure<TrackerConnectionDto>(Error.Forbidden("that consent was started by another user"));
        }

        if (AuthoringRules.Project(consent.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure<TrackerConnectionDto>(scopeError);
        }

        if (await AuthoringProjectProbe.MissingAsync(db, orgId, consent.ProjectId, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            return Result.Failure<TrackerConnectionDto>(missing);
        }

        // Consent before connection, the order a withdrawal and a disconnect lock in.
        await store.LockWriteConsentAsync(consent.ConsentId, cancellationToken).ConfigureAwait(false);
        var target = await store.LockForWriteAsync(consent.ProjectId, connectionId, cancellationToken).ConfigureAwait(false);
        if (target is null || target.Provider != consent.Provider)
        {
            return Result.Failure<TrackerConnectionDto>(TrackerErrors.ConnectionNotFound);
        }

        if (target.State != TrackerConnectionState.Active)
        {
            return Result.Failure<TrackerConnectionDto>(TrackerErrors.ReauthRequired);
        }

        // A bound connection must still reach its own site; an unbound one everything the read grant reached.
        var sameWorkspace = target.UpstreamResourceId is { } bound
            ? command.GrantedWorkspaces.Contains(bound, StringComparer.Ordinal)
            : command.CurrentWorkspaces.Count > 0
                && command.CurrentWorkspaces.All(id => command.GrantedWorkspaces.Contains(id, StringComparer.Ordinal));
        if (!sameWorkspace)
        {
            return Result.Failure<TrackerConnectionDto>(OtherWorkspace);
        }

        var view = await store.EnableWriteAsync(consent, command.Token, cancellationToken).ConfigureAwait(false);
        if (view is null)
        {
            return Result.Failure<TrackerConnectionDto>(TrackerErrors.ConsentInvalid);
        }

        audit.Describe(TrackerWriteAudit.Of(consent.ProjectId, view.Id, view.Provider, "write_enabled"));
        return Result.Success(TrackerConnectionMapping.ToDto(view));
    }
}

/// <summary>Handler of <see cref="WithdrawTrackerWriteCommand"/>.</summary>
[AuditedAction("tracker.connection.write_withdraw")]
[Permission(Permissions.Project.Write)]
internal sealed class WithdrawTrackerWriteCommandHandler(
    IRequestPrincipalAccessor principals,
    IRequestTenantContextAccessor tenant,
    ITrackerConnectionStore connections,
    ITrackerWriteStore store,
    IAuditTrail audit) : ICommandHandler<WithdrawTrackerWriteCommand, Result>
{
    /// <inheritdoc />
    public async ValueTask<Result> Handle(WithdrawTrackerWriteCommand command, CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(WithdrawTrackerWriteCommand));

        ArgumentNullException.ThrowIfNull(command);

        if (AuthoringRules.Project(command.ProjectId, principals, tenant) is { } scopeError)
        {
            return Result.Failure(scopeError);
        }

        var connection = await connections.FindAsync(command.ProjectId, command.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            return Result.Failure(TrackerErrors.ConnectionNotFound);
        }

        var withdrawn = await store.WithdrawWriteAsync(command.ProjectId, command.ConnectionId, cancellationToken)
            .ConfigureAwait(false);
        audit.Describe(TrackerWriteAudit.Of(
            command.ProjectId, connection.Id, connection.Provider, withdrawn ? "write_withdrawn" : "unchanged"));
        return Result.Success(StatusCodes.Status204NoContent);
    }
}
