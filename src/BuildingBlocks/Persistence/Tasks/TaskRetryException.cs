namespace Evidgate.BuildingBlocks.Persistence.Tasks;

/// <summary>
/// A failed attempt that asks for at least <see cref="MinimumDelay"/> before the next one, for a dependency that
/// named its own wait. Unlike <see cref="TaskDeferredException"/> it spends the attempt and dead-letters at the cap.
/// </summary>
public sealed class TaskRetryException : Exception
{
    /// <param name="errorCode">A fixed token for <c>last_error</c>; never tenant data.</param>
    /// <param name="minimumDelay">The floor under the backoff; the caller bounds it.</param>
    public TaskRetryException(string errorCode, TimeSpan minimumDelay)
        : base(errorCode) => MinimumDelay = minimumDelay;

    public TimeSpan MinimumDelay { get; }

    /// <summary>A lower attempt cap than the row's for this failure, so one repeating failure cannot hold a queue slot for long.</summary>
    public int? AttemptCap { get; init; }
}
