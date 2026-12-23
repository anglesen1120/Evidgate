using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>
/// The request-budget instruments of the API edge: how often a budget turns a request away, and how many partitions
/// the in-process limiter holds. Neither carries an address, org or caller.
/// </summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of requests turned away by an in-process budget.</summary>
    public const string IngressRejectedMetricName = "evidgate_ingress_rejected_total";

    // Observable only, so it is not one of the recorded names the metric inventory expects a measurement from.
    private const string IngressLimitKeysInstrument = "evidgate_ingress_limit_keys";

    private static long s_ingressPartitions;

    private static readonly Counter<long> IngressRejected = EvidgateMeter.Instance.CreateCounter<long>(
        IngressRejectedMetricName,
        unit: "{request}",
        description: "Requests turned away by an in-process request budget, by budget and status.");

    private static readonly ObservableGauge<long> IngressLimitKeys = EvidgateMeter.Instance.CreateObservableGauge(
        IngressLimitKeysInstrument,
        () => Interlocked.Read(ref s_ingressPartitions),
        unit: "{partition}",
        description: "Partitions the in-process request limiter holds.");

    /// <summary>Counts one refusal. <paramref name="policy"/> is the fixed name of a budget, never a key.</summary>
    public static void RecordIngressRejected(string policy, int status) =>
        IngressRejected.Add(1, new TagList { { "kind", policy }, { "code", status } });

    /// <summary>Tracks partitions being created (positive) and dropped (negative).</summary>
    public static void TrackIngressPartitions(int delta) => Interlocked.Add(ref s_ingressPartitions, delta);
}
