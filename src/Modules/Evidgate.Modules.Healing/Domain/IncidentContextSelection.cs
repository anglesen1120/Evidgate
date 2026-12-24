namespace Evidgate.Modules.Healing.Domain;

/// <summary>One artifact metadata row of an execution, as the selection rules read it.</summary>
/// <param name="Id">The artifact id.</param>
/// <param name="Kind"><c>trace</c>, <c>dom_snapshot</c> or <c>a11y_snapshot</c>.</param>
/// <param name="State">The artifact lifecycle state.</param>
/// <param name="AttemptNo">The attempt the artifact was captured for.</param>
/// <param name="AttemptId">The attempt the artifact is bound to, or null.</param>
/// <param name="Checksum">The content address.</param>
/// <param name="CreatedAt">When the metadata row was minted.</param>
internal sealed record IncidentContextArtifact(
    Guid Id, string Kind, string State, int AttemptNo, Guid? AttemptId, string? Checksum, DateTimeOffset CreatedAt);

/// <summary>A linked context file: only an attempt-bound, <c>ready</c> artifact is linked.</summary>
/// <param name="Kind">The artifact kind.</param>
/// <param name="Id">The artifact id.</param>
/// <param name="Checksum">The content address.</param>
internal sealed record IncidentLinkedFile(string Kind, Guid Id, string? Checksum);

/// <summary>The files selected for the three context kinds and the missing codes of those not linked.</summary>
internal sealed record IncidentFileSelection(
    IncidentLinkedFile? Trace,
    IncidentLinkedFile? Dom,
    IncidentLinkedFile? A11y,
    IReadOnlyList<string> Missing);

/// <summary>
/// Chooses at most one artifact per context kind. Only a <c>ready</c> artifact bound to the incident's attempt is
/// linked; everything else leaves the column null and names why. Another org or project is just absent: its rows are
/// never visible to the reader.
/// </summary>
internal static class IncidentContextSelection
{
    internal static IncidentFileSelection Select(IReadOnlyList<IncidentContextArtifact> artifacts, Guid attemptId, int attemptNo)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        var trace = SelectKind(artifacts, "trace", "trace", attemptId, attemptNo);
        var dom = SelectKind(artifacts, "dom_snapshot", "dom", attemptId, attemptNo);
        var a11y = SelectKind(artifacts, "a11y_snapshot", "a11y", attemptId, attemptNo);
        var missing = new List<string>(3);
        if (trace.Missing is not null) { missing.Add(trace.Missing); }
        if (dom.Missing is not null) { missing.Add(dom.Missing); }
        if (a11y.Missing is not null) { missing.Add(a11y.Missing); }
        return new(trace.File, dom.File, a11y.File, missing);
    }

    private static (IncidentLinkedFile? File, string? Missing) SelectKind(
        IReadOnlyList<IncidentContextArtifact> all, string kind, string prefix, Guid attemptId, int attemptNo)
    {
        var rows = all.Where(row => string.Equals(row.Kind, kind, StringComparison.Ordinal)).ToList();
        var linked = rows
            .Where(row => row.State == "ready" && row.AttemptId == attemptId)
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.Id)
            .FirstOrDefault();
        if (linked is not null)
        {
            return (new IncidentLinkedFile(kind, linked.Id, linked.Checksum), null);
        }

        var current = rows.Where(row => row.AttemptNo == attemptNo).ToList();
        if (current.Any(row => row.State == "ready" && row.AttemptId is null))
        {
            return (null, prefix + "_late");
        }

        if (current.Any(row => row.State is "pending_upload" or "uploaded"))
        {
            return (null, prefix + "_pending");
        }

        if (current.Any(row => row.State == "rejected"))
        {
            return (null, prefix + "_rejected");
        }

        if (current.Any(row => row.State is "pending_delete" or "deleted"))
        {
            return (null, prefix + "_deleted");
        }

        return rows.Any(row => row.State == "ready") ? (null, prefix + "_other_attempt") : (null, prefix + "_absent");
    }
}
