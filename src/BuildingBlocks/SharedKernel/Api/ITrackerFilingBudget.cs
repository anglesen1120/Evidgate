namespace Evidgate.BuildingBlocks.SharedKernel.Api;

/// <summary>One filing taken from a user's hourly budget, or refused.</summary>
/// <param name="Allowed">Whether the filing may proceed.</param>
/// <param name="RetryAfterSeconds">When the window reopens, for a refusal.</param>
public readonly record struct TrackerFilingBudgetDecision(bool Allowed, int RetryAfterSeconds);

/// <summary>Bounds how many issues one user files into connected trackers per hour.</summary>
public interface ITrackerFilingBudget
{
    /// <summary>Takes one filing; null when the counter cannot be read, which admits nothing.</summary>
    ValueTask<TrackerFilingBudgetDecision?> AcquireAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Takes one retry of an existing filing, counted apart from new filings.</summary>
    ValueTask<TrackerFilingBudgetDecision?> AcquireRetryAsync(Guid userId, CancellationToken cancellationToken);
}
