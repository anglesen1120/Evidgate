using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;

namespace Evidgate.Modules.Healing.Application;

/// <summary><see cref="IIncidentSnapshotReader"/>: metadata in a short read-only scope, the bytes after it closed.</summary>
internal sealed class IncidentSnapshotReader(
    ITenantScopeFactory scopes,
    ITenantDb db,
    ISnapshotArtifactReader artifacts,
    IncidentSnapshotLoader loader) : IIncidentSnapshotReader
{
    private const string Sql = """
        select a11y_artifact_id as "ArtifactId"
          from public.incident
         where org_id = @org_id
           and project_id = @project_id
           and id = @incident_id
        """;

    /// <inheritdoc />
    public async Task<IncidentSnapshotRead> ReadAsync(
        Guid orgId, Guid projectId, Guid incidentId, CancellationToken cancellationToken)
    {
        var (artifact, reason) = await FindAsync(orgId, projectId, incidentId, cancellationToken).ConfigureAwait(false);
        return artifact is null
            ? IncidentSnapshotRead.Refused(reason)
            : await loader.LoadAsync(artifact, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(SnapshotArtifact? Artifact, IncidentSnapshotReason Reason)> FindAsync(
        Guid orgId, Guid projectId, Guid incidentId, CancellationToken cancellationToken)
    {
        await using var scope = await scopes
            .BeginAsync(orgId, projectId: null, readOnlyTransaction: true, cancellationToken)
            .ConfigureAwait(false);
        var incident = await db
            .QuerySingleOrDefaultAsync<Incident>(
                Sql,
                new { org_id = orgId, project_id = projectId, incident_id = incidentId },
                cancellationToken)
            .ConfigureAwait(false);
        if (incident is null)
        {
            return (null, IncidentSnapshotReason.IncidentNotFound);
        }

        if (incident.ArtifactId is not { } artifactId)
        {
            return (null, IncidentSnapshotReason.Absent);
        }

        var artifact = await artifacts.FindAsync(orgId, projectId, artifactId, cancellationToken).ConfigureAwait(false);
        return artifact switch
        {
            null => (null, IncidentSnapshotReason.Absent),

            // First: a flagged artifact may also have left the ready state, and the flag is the reason that matters.
            { ScanState: "flagged" } => (null, IncidentSnapshotReason.Flagged),
            { State: not "ready" } => (null, IncidentSnapshotReason.NotReady),
            { ScanState: not "clean" } => (null, IncidentSnapshotReason.NotScanned),
            _ => (artifact, default),
        };
    }

    private sealed record Incident(Guid? ArtifactId);
}
