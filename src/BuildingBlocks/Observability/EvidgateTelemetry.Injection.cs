using System.Diagnostics.Metrics;

namespace Evidgate.BuildingBlocks.Observability;

/// <summary>The counter of injection signals that could not be stored.</summary>
public static partial class EvidgateTelemetry
{
    /// <summary>Counter of <c>injection_attempt</c> security events that could not be stored.</summary>
    public const string InjectionEventLostMetricName = "injection_event_lost_total";

    private static readonly Counter<long> InjectionEventLost = EvidgateMeter.Instance.CreateCounter<long>(
        InjectionEventLostMetricName,
        unit: "{event}",
        description: "injection_attempt security events that could not be stored; the generation they belong to went on.");

    /// <summary>Counts signals whose event was not stored.</summary>
    /// <param name="count">How many; zero records nothing.</param>
    public static void RecordInjectionEventsLost(int count)
    {
        if (count > 0)
        {
            InjectionEventLost.Add(count);
        }
    }
}
