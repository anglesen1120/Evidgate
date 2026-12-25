namespace Evidgate.Modules.Healing.Application;

/// <summary>Why an incident has no readable page outline. It carries no text on purpose.</summary>
internal enum IncidentSnapshotReason
{
    IncidentNotFound,
    Absent,
    NotReady,
    Flagged,
    NotScanned,
    TooLarge,
    FileUnavailable,
    DigestMismatch,
    Invalid,
}

/// <summary>The state of a toggle attribute that is set: fully, or partly.</summary>
internal enum IncidentSnapshotToggle
{
    On,
    Mixed,
}

/// <summary>One accessible element of the page. Every string is untrusted data.</summary>
internal sealed record IncidentSnapshotNode(
    int Depth,
    string Role,
    string? Name,
    int? Level,
    IncidentSnapshotToggle? Checked,
    IncidentSnapshotToggle? Pressed,
    bool Disabled,
    bool Expanded,
    bool Selected);

/// <summary>The outline of one failed page, in document order; <see cref="Truncated"/> says the producer cut it.</summary>
internal sealed record IncidentSnapshotPage(bool Truncated, IReadOnlyList<IncidentSnapshotNode> Nodes);

/// <summary>
/// Either the outline or the reason there is none. <see cref="Findings"/> are the rule ids and counts of the masking
/// applied to the names on this read; they never hold a value.
/// </summary>
internal sealed record IncidentSnapshotRead(
    IncidentSnapshotPage? Page,
    IncidentSnapshotReason? Reason,
    IReadOnlyList<RedactionFinding> Findings)
{
    internal static IncidentSnapshotRead Refused(IncidentSnapshotReason reason) => new(null, reason, []);
}

/// <summary>Reads the page outline of one incident for Healing; it places no write.</summary>
internal interface IIncidentSnapshotReader
{
    /// <summary>
    /// Opens its own short tenant scope, so it must be called with none open. Only a <c>ready</c>, <c>clean</c>
    /// artifact is read.
    /// </summary>
    Task<IncidentSnapshotRead> ReadAsync(Guid orgId, Guid projectId, Guid incidentId, CancellationToken cancellationToken);
}
