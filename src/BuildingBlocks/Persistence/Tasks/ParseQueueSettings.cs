namespace Evidgate.BuildingBlocks.Persistence.Tasks;

/// <summary>
/// Settings of the parse queue, registered by the composition that routes work into it. Its claim is not the batch
/// claim of the other queues: it hands out one row per pass, in turns between the orgs that have work, and never
/// lets one org hold more than its cap of live leases, so one org's backlog cannot take every parse slot.
/// </summary>
/// <param name="PerOrgConcurrency">Most rows of one org that may hold a live lease in the queue, across all workers.</param>
public sealed record ParseQueueSettings(int PerOrgConcurrency)
{
    /// <summary>The queue name. The fair claim's SQL repeats it as a literal so the partial indexes are provably usable.</summary>
    public const string QueueName = "parse";
}
