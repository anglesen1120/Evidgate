using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Healing.Contracts;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary><see cref="IIncidentContextGate"/> over the caller's tenant transaction.</summary>
internal sealed class IncidentContextGate(
    IIncidentSettleStore store,
    IIncidentAttemptFacts attemptFacts,
    IAttemptArtifactReader artifacts) : IIncidentContextGate
{
    /// <inheritdoc />
    public async ValueTask<bool> UsableAsync(Guid projectId, Guid incidentId, CancellationToken cancellationToken)
    {
        var row = await store.ReadAsync(projectId, incidentId, cancellationToken).ConfigureAwait(false);
        if (row?.ContentHash is null)
        {
            return false;
        }

        var (trace, dom, a11y) = row.Files;
        if (trace is null && dom is null && a11y is null)
        {
            return true;
        }

        var facts = await attemptFacts
            .FindAsync(projectId, row.RunId, row.AttemptId, cancellationToken)
            .ConfigureAwait(false);
        if (facts is null)
        {
            return false;
        }

        var found = await artifacts
            .ListAsync(projectId, row.RunId, row.ExecutionKey, facts.AttemptNo, cancellationToken)
            .ConfigureAwait(false);
        return IsReady(trace) && IsReady(dom) && IsReady(a11y);

        bool IsReady(Guid? file) =>
            file is null || found.Any(artifact => artifact.Id == file && artifact.State == "ready");
    }
}
