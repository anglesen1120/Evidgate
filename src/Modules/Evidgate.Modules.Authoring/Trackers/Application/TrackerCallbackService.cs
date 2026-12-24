using Evidgate.BuildingBlocks.Observability;
using Evidgate.BuildingBlocks.SharedKernel.Modules;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Authoring.Contracts;
using Mediator;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>How a consent that was consumed ended; the only detail a browser is told about it.</summary>
internal enum TrackerConsentOutcome { Connected, Cancelled, Failed }

/// <summary>
/// Where a browser goes back to after its consent was consumed: the org and project are the stored consent's, never a
/// request value, and the provider is the parsed one.
/// </summary>
/// <param name="OrgId">The consumed consent's org.</param>
/// <param name="ProjectId">The consumed consent's project.</param>
/// <param name="Provider">The parsed provider of the route.</param>
/// <param name="Outcome">How the consent ended.</param>
internal sealed record TrackerConsentReturn(Guid OrgId, Guid ProjectId, TrackerProvider Provider, TrackerConsentOutcome Outcome);

/// <summary>The callback's answer plus, once a consent was consumed, where the browser goes back to.</summary>
/// <param name="Result">The JSON answer, unchanged for a caller that is not a browser navigation.</param>
/// <param name="Return">Null until the consent was consumed: a refusal before that names no project.</param>
internal sealed record TrackerCallbackOutcome(Result<TrackerConnectionDto> Result, TrackerConsentReturn? Return);

/// <summary>
/// The browser's return from a tracker's consent page. Each Mediator message opens its own tenant transaction, so the
/// provider call sits between two short units and never inside one: take the consent, exchange the code, then store.
/// </summary>
/// <param name="mediator">Sends the two units.</param>
/// <param name="provider">The provider clients.</param>
/// <param name="tokens">The stored read grant, to prove a write consent reaches the same site or workspace.</param>
/// <param name="sources">Lists what each grant reaches.</param>
internal sealed class TrackerCallbackService(
    IMediator mediator,
    ITrackerProviderClient provider,
    ITrackerTokenSource tokens,
    IEnumerable<ITrackerImportSource> sources)
{
    /// <summary>Runs the callback.</summary>
    /// <param name="wireProvider">The provider segment of the route.</param>
    /// <param name="code">The authorization code query value.</param>
    /// <param name="state">The state query value.</param>
    /// <param name="providerError">The provider's <c>error</c> query value, when the user declined.</param>
    /// <param name="cancellationToken">Cancels the callback.</param>
    /// <returns>The new connection or the error to answer, and the return target once the consent was consumed.</returns>
    public async ValueTask<TrackerCallbackOutcome> CompleteAsync(
        string? wireProvider,
        string? code,
        string? state,
        string? providerError,
        CancellationToken cancellationToken)
    {
        using var activity = EvidgateTelemetry.StartModuleActivity(ModuleName.Authoring, nameof(TrackerCallbackService));

        if (!TrackerProviders.TryParse(wireProvider, out var kind))
        {
            return new TrackerCallbackOutcome(Result.Failure<TrackerConnectionDto>(TrackerErrors.ConnectionNotFound), null);
        }

        // The first unit checks the permission, then the shape and caps of every query value, then takes the consent.
        var taken = await mediator
            .Send(new TakeTrackerConsentCommand(kind, state, code, providerError), cancellationToken)
            .ConfigureAwait(false);
        if (!taken.IsSuccess)
        {
            return new TrackerCallbackOutcome(Result.Failure<TrackerConnectionDto>(taken.Error!), null);
        }

        var consent = taken.Value;
        TrackerCallbackOutcome Ended(Result<TrackerConnectionDto> result, TrackerConsentOutcome outcome) =>
            new(result, new TrackerConsentReturn(consent.OrgId, consent.ProjectId, consent.Provider, outcome));

        if (!string.IsNullOrEmpty(providerError))
        {
            // The state is spent and nothing is stored: a declined consent cannot be completed later.
            return Ended(Result.Failure<TrackerConnectionDto>(TrackerErrors.ConsentDenied), TrackerConsentOutcome.Cancelled);
        }

        // No transaction is open here: the provider call holds no connection and no row lock.
        var token = await provider
            .ExchangeAsync(kind, code!, consent.PkceVerifier, consent.WriteConnectionId is not null, cancellationToken)
            .ConfigureAwait(false);
        if (token is null)
        {
            return Ended(Result.Failure<TrackerConnectionDto>(TrackerErrors.ExchangeFailed), TrackerConsentOutcome.Failed);
        }

        var stored = consent.WriteConnectionId is { } connectionId
            ? await EnableWriteAsync(consent, connectionId, token, cancellationToken).ConfigureAwait(false)
            : await mediator.Send(new CompleteTrackerConnectionCommand(consent, token), cancellationToken).ConfigureAwait(false);

        return Ended(stored, stored.IsSuccess ? TrackerConsentOutcome.Connected : TrackerConsentOutcome.Failed);
    }

    private async ValueTask<Result<TrackerConnectionDto>> EnableWriteAsync(
        PendingConsent consent, Guid connectionId, TrackerToken granted, CancellationToken cancellationToken)
    {
        var current = await tokens
            .GetAsync(consent.OrgId, consent.ProjectId, connectionId, rejectedToken: null, cancellationToken)
            .ConfigureAwait(false);
        if (current is not TrackerTokenResult.Usable usable)
        {
            return Result.Failure<TrackerConnectionDto>(TrackerErrors.ReauthRequired);
        }

        var source = sources.Single(candidate => candidate.Provider == consent.Provider);
        var before = await source.ListResourcesAsync(usable.AccessToken, cancellationToken).ConfigureAwait(false);
        var after = await source.ListResourcesAsync(granted.AccessToken, cancellationToken).ConfigureAwait(false);
        if (before is null || after is null)
        {
            return Result.Failure<TrackerConnectionDto>(TrackerErrors.ExchangeFailed);
        }

        return await mediator
            .Send(
                new EnableTrackerWriteCommand(
                    consent, granted, [.. before.Select(item => item.Id)], [.. after.Select(item => item.Id)]),
                cancellationToken)
            .ConfigureAwait(false);
    }
}
