using Evidgate.BuildingBlocks.Persistence.Tenancy;

namespace Evidgate.Modules.Healing.Application;

/// <summary>The incident row the capture locks before it reads anything.</summary>
/// <param name="Id">The incident id.</param>
/// <param name="AttemptId">The failing attempt the context belongs to.</param>
/// <param name="CaseRevisionId">The pinned case revision.</param>
/// <param name="ExecutionKey">The execution identity.</param>
/// <param name="ContentHash">The stored content hash, or null while no context exists.</param>
/// <param name="CaseId">The failing case, part of the fingerprint.</param>
internal sealed record IncidentContextTarget(
    Guid Id, Guid AttemptId, Guid CaseRevisionId, string ExecutionKey, string? ContentHash, Guid CaseId);

/// <summary>The single update that writes an incident's context columns.</summary>
/// <param name="ErrorText">The masked error text, or null.</param>
/// <param name="ErrorTextTruncated">Whether the error text was cut, or null without text.</param>
/// <param name="ErrorClass">The failure class.</param>
/// <param name="LocatorStrategy">The stored locator strategy, or null.</param>
/// <param name="OldLocator">The masked lookup value, or null.</param>
/// <param name="OldLocatorName">The masked accessible name, or null.</param>
/// <param name="LocatorAction">The validated action, or null.</param>
/// <param name="SuiteRevisionId">The suite revision the run was pinned to.</param>
/// <param name="EnvironmentRevisionId">The environment revision the run was pinned to.</param>
/// <param name="DomArtifactId">The linked DOM snapshot, or null.</param>
/// <param name="A11yArtifactId">The linked accessibility snapshot, or null.</param>
/// <param name="TraceArtifactId">The linked trace, or null.</param>
/// <param name="ContentHash">The content hash.</param>
/// <param name="RedactionReportHash">The merged redaction report hash.</param>
/// <param name="ContextMissing">Sorted codes of what could not be captured.</param>
/// <param name="Fingerprint">The fingerprint of the values written beside it, written with them once.</param>
internal sealed record IncidentContextWrite(
    string? ErrorText,
    bool? ErrorTextTruncated,
    string ErrorClass,
    string? LocatorStrategy,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    Guid SuiteRevisionId,
    Guid EnvironmentRevisionId,
    Guid? DomArtifactId,
    Guid? A11yArtifactId,
    Guid? TraceArtifactId,
    string ContentHash,
    string RedactionReportHash,
    IReadOnlyList<string> ContextMissing,
    IncidentFingerprint Fingerprint);

/// <summary>The stored columns of one captured incident that has no fingerprint yet.</summary>
internal sealed record IncidentUnfingerprinted(
    Guid Id,
    Guid CaseId,
    string ErrorClass,
    string? LocatorStrategy,
    string? OldLocator,
    string? OldLocatorName,
    string? LocatorAction,
    string? ErrorText);

/// <summary>The persistence seam of the capture and the fingerprint backfill over the incident row itself.</summary>
internal interface IIncidentContextStore
{
    /// <summary>Locks the incident row of the tenant's scope (must match its project and run), or null when absent.</summary>
    Task<IncidentContextTarget?> LockAsync(
        Guid projectId, Guid runId, Guid incidentId, CancellationToken cancellationToken);

    /// <summary>Writes the context where it is still absent; answers the number of rows written (0 or 1).</summary>
    Task<int> WriteAsync(
        Guid incidentId, IncidentContextWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// Locks up to <paramref name="limit"/> captured incidents of the tenant's scope that have no fingerprint version,
    /// skipping rows another worker holds.
    /// </summary>
    Task<IReadOnlyList<IncidentUnfingerprinted>> LockUnfingerprintedAsync(int limit, CancellationToken cancellationToken);

    /// <summary>Writes each fingerprint where the row still has no version; answers the number of rows written.</summary>
    Task<int> WriteFingerprintsAsync(
        IReadOnlyList<(Guid IncidentId, IncidentFingerprint Fingerprint)> fingerprints,
        CancellationToken cancellationToken);
}
