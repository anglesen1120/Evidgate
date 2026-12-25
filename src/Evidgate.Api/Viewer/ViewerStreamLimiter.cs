using System.Threading.RateLimiting;
using Evidgate.Modules.Evidence.Application.Viewer;
using Microsoft.Extensions.Options;

namespace Evidgate.Api.Viewer;

/// <summary>
/// How many reports stream at once, in this process and per organization, so large files or slow readers cannot
/// hold every connection to the store. Nothing queues: a full limit refuses at once.
/// </summary>
internal sealed class ViewerStreamLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<Guid> _perOrg;
    private readonly PartitionedRateLimiter<Guid> _process;
    private readonly PartitionedRateLimiter<Guid> _chain;

    public ViewerStreamLimiter(IOptions<ViewerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var perOrg = Permits(options.Value.MaxStreamsPerOrg);
        var process = Permits(options.Value.MaxStreams);
        _perOrg = PartitionedRateLimiter.Create<Guid, Guid>(
            org => RateLimitPartition.GetConcurrencyLimiter(org, _ => perOrg));
        _process = PartitionedRateLimiter.Create<Guid, int>(
            _ => RateLimitPartition.GetConcurrencyLimiter(0, _ => process));

        // The organization first, so a refused organization never takes a process-wide permit.
        _chain = PartitionedRateLimiter.CreateChained(_perOrg, _process);
    }

    /// <summary>One stream's lease; check <see cref="RateLimitLease.IsAcquired"/> and dispose it when the stream ends.</summary>
    internal RateLimitLease Acquire(Guid orgId) => _chain.AttemptAcquire(orgId);

    public void Dispose()
    {
        _chain.Dispose();
        _perOrg.Dispose();
        _process.Dispose();
    }

    private static ConcurrencyLimiterOptions Permits(int count) => new() { PermitLimit = count, QueueLimit = 0 };
}
