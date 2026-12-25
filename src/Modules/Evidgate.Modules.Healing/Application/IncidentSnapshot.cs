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

/// <summary>What the outline was taken of.</summary>
internal enum IncidentSnapshotScope
{
    /// <summary>One element's subtree, or nothing that can be placed: proves nothing about uniqueness.</summary>
    Element,

    /// <summary>
    /// The whole document the failed locator searched (the main frame, or that frame for a Frame object), never "the
    /// top page", taken at the failure.
    /// </summary>
    Page,

    /// <summary>
    /// The whole main document of a page, written when the test ended: it may be a later state or another page, so it
    /// is never proof of uniqueness by itself.
    /// </summary>
    PageAtEnd,
}

/// <summary>
/// The outline of one failed page, in document order; <see cref="Truncated"/> says the producer cut it. Uniqueness is
/// proven only inside the searched document, when <see cref="Scope"/> is <c>Page</c> and it is not truncated.
/// </summary>
internal sealed record IncidentSnapshotPage(
    IncidentSnapshotScope Scope,
    bool Truncated,
    IReadOnlyList<IncidentSnapshotNode> Nodes);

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
