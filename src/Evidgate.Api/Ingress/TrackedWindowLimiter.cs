using System.Threading.RateLimiting;

namespace Evidgate.Api.Ingress;

/// <summary>
/// A fixed window that reports when its partition is created and dropped, so the number of live partitions can be
/// measured. The partitioned limiter replenishes it and disposes it once it has been idle.
/// </summary>
internal sealed class TrackedWindowLimiter : ReplenishingRateLimiter
{
    private readonly FixedWindowRateLimiter _window;
    private readonly Action<int> _track;
    private int _dropped;

    public TrackedWindowLimiter(int permits, TimeSpan window, Action<int> track)
    {
        _window = new FixedWindowRateLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = window,
            QueueLimit = 0,
            AutoReplenishment = false,
        });
        _track = track;
        _track(1);
    }

    public override TimeSpan? IdleDuration => _window.IdleDuration;

    public override bool IsAutoReplenishing => false;

    public override TimeSpan ReplenishmentPeriod => _window.ReplenishmentPeriod;

    public override bool TryReplenish() => _window.TryReplenish();

    public override RateLimiterStatistics? GetStatistics() => _window.GetStatistics();

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => _window.AttemptAcquire(permitCount);

    protected override ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken) =>
        _window.AcquireAsync(permitCount, cancellationToken);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Drop();
        }

        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        Drop();
        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    private void Drop()
    {
        if (Interlocked.Exchange(ref _dropped, 1) == 0)
        {
            _window.Dispose();
            _track(-1);
        }
    }
}
