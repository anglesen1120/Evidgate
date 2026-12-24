using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Npgsql;

namespace Evidgate.Modules.Identity.Ci;

// The shared PostgreSQL window, so the bound holds across replicas.
internal sealed class TrackerFilingBudget(ExchangeRateLimiter limiter) : ITrackerFilingBudget
{
    public ValueTask<TrackerFilingBudgetDecision?> AcquireAsync(Guid userId, CancellationToken cancellationToken) =>
        TakeAsync("user", userId, cancellationToken);

    public ValueTask<TrackerFilingBudgetDecision?> AcquireRetryAsync(Guid userId, CancellationToken cancellationToken) =>
        TakeAsync("retry", userId, cancellationToken);

    private async ValueTask<TrackerFilingBudgetDecision?> TakeAsync(
        string partition, Guid userId, CancellationToken cancellationToken)
    {
        try
        {
            var decision = await limiter
                .AcquireAsync(
                    RateSurface.TrackerFiling,
                    string.Create(CultureInfo.InvariantCulture, $"{partition}:{userId:D}"),
                    cost: 1,
                    cancellationToken)
                .ConfigureAwait(false);
            return new TrackerFilingBudgetDecision(decision.Allowed, decision.RetryAfterSeconds);
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}
