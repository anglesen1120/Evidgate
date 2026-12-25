namespace Evidgate.Modules.Orchestrator.Contracts;

/// <summary>
/// One repair another module registers with the hourly consistency sweep. The sweep's dispatcher owns the schedule,
/// the per-organization fan-out and the retry; a participant owns one question about its own module's rows and answers
/// it for a single organization. Registered with <c>TryAddEnumerable</c> as a scoped service, so one module never needs
/// a schedule of its own to look for rows a lost message left behind.
/// </summary>
public interface IConsistencySweepParticipant
{
    /// <summary>
    /// The participant's closed snake_case name: it labels the sweep's log lines and its metric, so it never carries a
    /// tenant, an id or free text.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Looks for and repairs the participant's inconsistencies in <paramref name="orgId"/>. The dispatcher has opened the
    /// organization's write tenant transaction around this call and commits it when the call returns, so everything the
    /// participant writes commits together or, when it throws, not at all. No other participant's work shares that
    /// transaction.
    /// </summary>
    /// <param name="orgId">The organization the ambient tenant scope runs as.</param>
    /// <param name="cancellationToken">Cancellation of the sweep task.</param>
    /// <returns>The number of repairs made; zero when the organization is consistent.</returns>
    Task<int> SweepAsync(Guid orgId, CancellationToken cancellationToken);
}
