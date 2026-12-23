using System.Diagnostics;
using Evidgate.Api.Ingress;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hosts.IntegrationTests;

/// <summary>
/// The in-process budgets without HTTP: a 100 000-address spray stays inside the partition bound and a managed
/// memory cap, idle partitions are dropped back to zero, and a limiter that cannot be checked admits reads only
/// while every other policy refuses 503.
/// </summary>
public sealed class IngressLimiterTests(ITestOutputHelper output)
{
    private const int SprayedKeys = 100_000;

    private const long MemoryCapBytes = 32L * 1024 * 1024;

    [Fact]
    public void Address_Spray_Stays_Within_The_Partition_Bound_And_A_Managed_Memory_Cap()
    {
        var options = new IngressOptions
        {
            MaxAddressPartitions = 256,
            AnonymousPermits = 1_000_000,
            AddressWindowSeconds = 60,
        };
        using var limiter = new IngressLimiter(Options.Create(options), NullLogger<IngressLimiter>.Instance);

        // One call warms the types and the first partition before the baseline is measured.
        limiter.Refuse(IngressPolicy.Anonymous, limiter.AddressPartition("198.51.100.0"));
        var before = SettledMemory();

        for (var i = 0; i < SprayedKeys; i++)
        {
            // Four octets keep every sprayed key distinct across the whole range.
            var key = $"10.{i / 65_536}.{(i / 256) % 256}.{i % 256}";
            limiter.Refuse(IngressPolicy.Anonymous, limiter.AddressPartition(key));
        }

        var live = limiter.LivePartitions;
        var delta = SettledMemory() - before;
        output.WriteLine(
            $"sprayed {SprayedKeys} distinct addresses: live partitions {live}, managed memory delta {delta} bytes");

        Assert.InRange(live, 1, options.MaxAddressPartitions);
        Assert.True(
            delta < MemoryCapBytes,
            $"managed memory grew by {delta} bytes for {SprayedKeys} addresses (cap {MemoryCapBytes} bytes)");
    }

    [Fact]
    public async Task Idle_Partitions_Are_Dropped_Back_To_Zero()
    {
        var options = new IngressOptions
        {
            MaxAddressPartitions = 64,
            AnonymousPermits = 10,
            AddressWindowSeconds = 1,
        };
        using var limiter = new IngressLimiter(Options.Create(options), NullLogger<IngressLimiter>.Instance);
        for (var i = 0; i < 16; i++)
        {
            limiter.Refuse(IngressPolicy.Anonymous, limiter.AddressPartition($"198.51.100.{i}"));
        }

        Assert.True(limiter.LivePartitions > 0, "the sprayed partitions must be tracked while they are live");

        var stopwatch = Stopwatch.StartNew();
        while (limiter.LivePartitions > 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(60))
        {
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }

        output.WriteLine(
            $"live partitions {limiter.LivePartitions} after {stopwatch.Elapsed.TotalSeconds:F1} s idle");
        Assert.Equal(0, limiter.LivePartitions);
    }

    [Fact]
    public void A_Disposed_Limiter_Admits_OrgRead_And_Refuses_Other_Policies_With_503()
    {
        var limiter = new IngressLimiter(Options.Create(new IngressOptions()), NullLogger<IngressLimiter>.Instance);
        limiter.Dispose();

        Assert.Null(limiter.Refuse(IngressPolicy.OrgRead, "o:1"));
        Assert.Null(limiter.Refuse(IngressPolicy.OrgRead, "o:1", permits: 0));

        foreach (var policy in new[]
                 {
                     IngressPolicy.OrgPresign,
                     IngressPolicy.CallerPresign,
                     IngressPolicy.Anonymous,
                     IngressPolicy.AuthFailure,
                 })
        {
            var refusal = limiter.Refuse(policy, "o:1/p:1");
            Assert.NotNull(refusal);
            Assert.Equal(503, refusal.Value.Status);
            Assert.Equal(1, refusal.Value.RetryAfterSeconds);

            // A charge that cannot be checked is swallowed, never thrown into the request.
            limiter.Charge(policy, "o:1/p:1");
        }
    }

    private static long SettledMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }
}
