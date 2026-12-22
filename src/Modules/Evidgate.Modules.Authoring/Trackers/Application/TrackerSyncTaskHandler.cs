using Evidgate.BuildingBlocks.Persistence.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace Evidgate.Modules.Authoring.Trackers.Application;

/// <summary>
/// The queue's entry into <see cref="TrackerSyncJob"/>. It opens its own scopes inside the job because the provider is
/// read with no transaction open, which the consumer's one attempt transaction must never span.
/// </summary>
internal sealed class TrackerSyncTaskHandler(IServiceScopeFactory serviceScopes) : ITransactionlessTaskHandler<TrackerSyncPayload>
{
    /// <inheritdoc />
    public string TaskType => TrackerSyncTasks.RunType;

    /// <inheritdoc />
    public async ValueTask HandleAsync(TrackerSyncPayload payload, Guid orgId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (payload.OrgId != orgId)
        {
            // The task row's org is the only tenant the handler may run under; a payload naming another is misrouted.
            throw new InvalidOperationException("the tracker sync task names another organization");
        }

        await using var services = serviceScopes.CreateAsyncScope();
        await services.ServiceProvider
            .GetRequiredService<TrackerSyncJob>()
            .RunAsync(payload, cancellationToken)
            .ConfigureAwait(false);
    }
}
