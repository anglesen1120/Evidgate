namespace Evidgate.Modules.Healing.Contracts;

/// <summary>Whether an incident's evidence can still be used to generate from it, judged when it is asked.</summary>
public interface IIncidentContextGate
{
    /// <summary>
    /// True only when the incident's context was captured and every file it links is <c>ready</c> now; a file rejected
    /// or deleted since answers false, and so does an incident the tenant scope cannot see. Nothing is cached.
    /// </summary>
    /// <param name="projectId">The project of the incident.</param>
    /// <param name="incidentId">The incident.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    ValueTask<bool> UsableAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken);
}
