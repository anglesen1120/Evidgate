using System.ComponentModel.DataAnnotations;

namespace Evidgate.Modules.Orchestrator.Application.Hosted;

/// <summary>The deployment's switches for hosted runs (<c>EVIDGATE:Hosted</c>).</summary>
internal sealed class HostedRunOptions
{
    internal const string SectionName = "EVIDGATE:Hosted";

    /// <summary>
    /// Whether a hosted run may be requested at all. Off by default and stays off until the worker, the egress
    /// filter and the usage limits exist: an admitted job that nothing can run only times out.
    /// </summary>
    public bool AdmissionEnabled { get; set; }

    /// <summary>The runner image a job document pins, <c>sha256:</c> + 64 hex; without one no run is created.</summary>
    [RegularExpression(@"\Asha256:[0-9a-f]{64}\z", ErrorMessage = "EVIDGATE:Hosted:RunnerImageDigest must be sha256:<64 lower-case hex>")]
    public string? RunnerImageDigest { get; set; }

    /// <summary>Hosted jobs one organization may have leased or running at one time.</summary>
    [Range(1, 10)]
    public int ConcurrentJobsPerOrganization { get; set; } = 2;

    /// <summary>Seconds a hosted job may wait for a runner before it ends unschedulable.</summary>
    [Range(1, 86_400)]
    public int QueueTimeoutSeconds { get; set; } = 900;
}
