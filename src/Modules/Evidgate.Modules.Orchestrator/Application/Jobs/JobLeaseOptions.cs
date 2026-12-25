using System.ComponentModel.DataAnnotations;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>Lease timing of agent jobs.</summary>
internal sealed class JobLeaseOptions : IValidatableObject
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "EVIDGATE:Jobs:Lease";

    /// <summary>How long a lease lives without a heartbeat.</summary>
    [Range(15, 3600, ErrorMessage = "EVIDGATE__JOBS__LEASE__LEASESECONDS must be 15 to 3600.")]
    public int LeaseSeconds { get; set; } = 90;

    /// <summary>How often a claim tells the agent to send a heartbeat.</summary>
    [Range(1, 600, ErrorMessage = "EVIDGATE__JOBS__LEASE__HEARTBEATINTERVALSECONDS must be 1 to 600.")]
    public int HeartbeatIntervalSeconds { get; set; } = 15;

    /// <summary>How many leases one job may use before an expiry makes it lost.</summary>
    [Range(1, 100, ErrorMessage = "EVIDGATE__JOBS__LEASE__MAXLEASES must be 1 to 100.")]
    public int MaxLeases { get; set; } = 5;

    /// <inheritdoc />
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // Two lost heartbeats in a row must not expire a live agent's lease.
        if (HeartbeatIntervalSeconds * 3 > LeaseSeconds)
        {
            yield return new ValidationResult(
                "EVIDGATE__JOBS__LEASE__HEARTBEATINTERVALSECONDS must be at most a third of EVIDGATE__JOBS__LEASE__LEASESECONDS.",
                [nameof(HeartbeatIntervalSeconds), nameof(LeaseSeconds)]);
        }
    }
}
