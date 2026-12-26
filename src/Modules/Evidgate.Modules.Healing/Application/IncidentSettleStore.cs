using Evidgate.Modules.Healing.Domain;

namespace Evidgate.Modules.Healing.Application;

/// <summary>A run that still has incidents with an unsettled context.</summary>
internal sealed record PendingIncidentRun(Guid RunId, Guid ProjectId);

/// <summary>One incident row as the settle and the evidence gate read it.</summary>
/// <param name="Id">The incident id.</param>
/// <param name="RunId">The run it belongs to.</param>
/// <param name="AttemptId">The failing attempt.</param>
/// <param name="ExecutionKey">The execution identity.</param>
/// <param name="ContentHash">The capture's hash, or null while nothing was captured.</param>
/// <param name="TraceArtifactId">The linked trace, or null.</param>
/// <param name="DomArtifactId">The linked DOM snapshot, or null.</param>
/// <param name="A11yArtifactId">The linked accessibility snapshot, or null.</param>
/// <param name="ContextMissing">The stored reasons as JSON array text, or null while nothing was captured.</param>
internal sealed record IncidentContextRow(
    Guid Id,
    Guid RunId,
    Guid AttemptId,
    string ExecutionKey,
    string? ContentHash,
    Guid? TraceArtifactId,
    Guid? DomArtifactId,
    Guid? A11yArtifactId,
    string? ContextMissing)
{
    /// <summary>The linked files.</summary>
    public IncidentContextFiles Files => new(TraceArtifactId, DomArtifactId, A11yArtifactId);
}

/// <summary>What one incident is closed with; a null settlement closes an uncaptured one as partial.</summary>
internal sealed record IncidentSettlementWrite(Guid IncidentId, IncidentContextSettlement? Settlement);

/// <summary>One incident the settle wrote, and whether its current label asks for a locator proposal.</summary>
internal sealed record SettledIncident(Guid Id, bool TestDrift);

/// <summary>The persistence seam of the context settle and the evidence gate, inside the caller's tenant scope.</summary>
internal interface IIncidentSettleStore
{
    /// <summary>The next runs after <paramref name="after"/> that have a pending incident, in run id order.</summary>
    Task<IReadOnlyList<PendingIncidentRun>> ListPendingRunsAsync(Guid after, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Locks the run's pending incidents, skipping rows another worker holds. An uncaptured one is returned only once it
    /// is old enough that its capture cannot merely be queued; <paramref name="refusedRunOnly"/> returns only those old
    /// enough to be closed without their run's freeze.
    /// </summary>
    Task<IReadOnlyList<IncidentContextRow>> LockPendingAsync(
        Guid projectId, Guid runId, int limit, bool refusedRunOnly, CancellationToken cancellationToken);

    /// <summary>Settles the still-pending ones in one statement and returns those it wrote.</summary>
    Task<IReadOnlyList<SettledIncident>> SettleAsync(
        IReadOnlyList<IncidentSettlementWrite> writes, CancellationToken cancellationToken);

    /// <summary>The incident of the project, or null when the scope sees none.</summary>
    Task<IncidentContextRow?> ReadAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken);
}
