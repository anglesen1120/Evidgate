using System.Globalization;
using System.Threading.RateLimiting;
using Evidgate.BuildingBlocks.Observability;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Ingress;

/// <summary>The in-process request budgets; each has its own partitions.</summary>
public enum IngressPolicy
{
    OrgRead,
    OrgPresign,
    CallerPresign,
    Anonymous,
    AuthFailure,
}

/// <summary>Why a request is turned away: 429 over budget, 503 when the budget cannot be checked.</summary>
public readonly record struct IngressRefusal(int Status, int RetryAfterSeconds);

/// <summary>
/// Fixed-window budgets on the ASP.NET Core partitioned limiter. Partitions live only in this process, and idle ones
/// are dropped. Only routes without a shared PostgreSQL limiter spend here.
/// </summary>
public sealed partial class IngressLimiter : IAsyncDisposable, IDisposable
{
    private readonly Budget[] _budgets;
    private readonly int _addressPartitions;
    private readonly ILogger<IngressLimiter> _logger;
    private int _livePartitions;

    public IngressLimiter(IOptions<IngressOptions> options, ILogger<IngressLimiter> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        var value = options.Value;
        _logger = logger;
        _addressPartitions = value.MaxAddressPartitions;

        // Indexed by IngressPolicy.
        _budgets =
        [
            Create("org_read", value.OrgReadPermits, value.OrgReadWindowSeconds),
            Create("org_presign", value.OrgPresignPermits, value.PresignWindowSeconds),
            Create("caller_presign", value.CallerPresignPermits, value.PresignWindowSeconds),
            Create("anonymous", value.AnonymousPermits, value.AddressWindowSeconds),
            Create("auth_failure", value.AuthFailurePermits, value.AddressWindowSeconds),
        ];
    }

    /// <summary>Partitions currently held, over all budgets.</summary>
    public int LivePartitions => Volatile.Read(ref _livePartitions);

    /// <summary>
    /// The partition of a client address. Addresses are hashed, with the runtime's per-process seed, into a fixed
    /// number of partitions, so a spray of source addresses cannot grow memory without bound.
    /// </summary>
    public string AddressPartition(string clientKey) =>
        ((uint)clientKey.GetHashCode(StringComparison.Ordinal) % (uint)_addressPartitions)
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Spends one permit, or with <paramref name="permits"/> zero only asks whether any is left. Null admits.
    /// </summary>
    public IngressRefusal? Refuse(IngressPolicy policy, string partition, int permits = 1)
    {
        var budget = _budgets[(int)policy];
        try
        {
            using var lease = Acquire(budget, partition, permits);
            if (lease.IsAcquired)
            {
                return null;
            }

            var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                ? (int)Math.Ceiling(retryAfter.TotalSeconds)
                : budget.WindowSeconds;

            EvidgateTelemetry.RecordIngressRejected(budget.Label, StatusCodes.Status429TooManyRequests);
            return new IngressRefusal(StatusCodes.Status429TooManyRequests, Math.Max(1, wait));
        }
        catch (Exception exception)
        {
            LogFault(budget.Label, exception);

            // A broken read budget must not take reads down; every other budget guards something and refuses.
            if (policy == IngressPolicy.OrgRead)
            {
                return null;
            }

            EvidgateTelemetry.RecordIngressRejected(budget.Label, StatusCodes.Status503ServiceUnavailable);
            return new IngressRefusal(StatusCodes.Status503ServiceUnavailable, 1);
        }
    }

    /// <summary>Spends one permit for something that has already happened, so there is nothing to refuse.</summary>
    public void Charge(IngressPolicy policy, string partition)
    {
        var budget = _budgets[(int)policy];
        try
        {
            using var lease = Acquire(budget, partition, permits: 1);
        }
        catch (Exception exception)
        {
            LogFault(budget.Label, exception);
        }
    }

    public void Dispose()
    {
        foreach (var budget in _budgets)
        {
            budget.Limiter.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var budget in _budgets)
        {
            await budget.Limiter.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static RateLimitLease Acquire(Budget budget, string partition, int permits)
    {
        try
        {
            return budget.Limiter.AttemptAcquire(partition, permits);
        }
        catch (ObjectDisposedException)
        {
            // Idle eviction can drop the partition between its lookup and its use; the next lookup makes a new one.
            return budget.Limiter.AttemptAcquire(partition, permits);
        }
    }

    private Budget Create(string label, int permits, int windowSeconds)
    {
        var window = TimeSpan.FromSeconds(windowSeconds);
        Func<string, RateLimiter> factory = _ => new TrackedWindowLimiter(permits, window, Track);

        return new Budget(
            label,
            windowSeconds,
            PartitionedRateLimiter.Create<string, string>(partition => RateLimitPartition.Get(partition, factory)));
    }

    private void Track(int delta)
    {
        Interlocked.Add(ref _livePartitions, delta);
        EvidgateTelemetry.TrackIngressPartitions(delta);
    }

    [LoggerMessage(EventId = 1210, Level = LogLevel.Error, Message = "The {Policy} request budget could not be checked")]
    private partial void LogFault(string policy, Exception exception);

    private sealed record Budget(string Label, int WindowSeconds, PartitionedRateLimiter<string> Limiter);
}
