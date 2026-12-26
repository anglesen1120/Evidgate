using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Evidence.Contracts;
using Evidgate.Modules.Evidence.Infrastructure.Persistence;

namespace Evidgate.Modules.Evidence.Application.Reports;

/// <summary>Why the results of an uploaded report are not in the run.</summary>
internal static class UnreadReportReasons
{
    /// <summary>The parse has not ended yet.</summary>
    internal const string Pending = "pending";

    /// <summary>The artifact was rejected (unsafe or over a limit).</summary>
    internal const string Rejected = "rejected";

    /// <summary>The parser could not read the document.</summary>
    internal const string Malformed = "malformed";

    /// <summary>The parse task failed every attempt.</summary>
    internal const string GaveUp = "gave_up";

    /// <summary>The parse ended without writing results (for example the run no longer accepted evidence).</summary>
    internal const string Skipped = "skipped";

    /// <summary>No shard of the manifest names a producer, and the file is not an HTML page.</summary>
    internal const string ProducerUnknown = ParseRawReportPayload.ProducerUnknown;

    /// <summary>The manifest's shards name different producers.</summary>
    internal const string ProducerAmbiguous = ParseRawReportPayload.ProducerAmbiguous;

    /// <summary>The manifest's producer word is not one a parser can be looked up by.</summary>
    internal const string ProducerInvalid = ParseRawReportPayload.ProducerInvalid;

    /// <summary>The producer's parser is registered but this Worker has not loaded it.</summary>
    internal const string ParserUnavailable = "parser_unavailable";
}

/// <summary>One report of a run whose results were not read.</summary>
/// <param name="ArtifactId">The report's artifact.</param>
/// <param name="ExecutionKey">The planned execution it was uploaded for.</param>
/// <param name="AttemptNo">The attempt it was uploaded for.</param>
/// <param name="Reason">One of <see cref="UnreadReportReasons"/>.</param>
/// <param name="ReplacedBy">The later report that was read in its place, or null while it still counts as missing.</param>
internal sealed record UnreadReport(
    Guid ArtifactId,
    string ExecutionKey,
    int AttemptNo,
    string Reason,
    Guid? ReplacedBy);

/// <summary>One scheduled report as <see cref="ReportReadStateSql"/> answers it.</summary>
internal sealed class ScheduledReportRow
{
    public Guid ArtifactId { get; set; }

    public string ExecutionKey { get; set; } = string.Empty;

    public int AttemptNo { get; set; }

    public bool Rejected { get; set; }

    public bool Pending { get; set; }

    public bool GaveUp { get; set; }

    public bool Read { get; set; }

    public bool MappedCases { get; set; }

    /// <summary>The manifest named a producer on purpose and no parser is registered for it.</summary>
    public bool NamedUnsupported { get; set; }

    /// <summary>The reason word of an <c>unsupported</c> row, or null.</summary>
    public string? UnsupportedReason { get; set; }

    public bool Html { get; set; }

    public bool Malformed { get; set; }
}

/// <summary>
/// The one answer to "which reports of this run were not read", shared by the freeze, the reconciler's wait and the
/// report list.
/// </summary>
internal static class UnreadReports
{
    internal static async Task<IReadOnlyList<UnreadReport>> ReadAsync(
        ITenantDb db,
        Guid orgId,
        Guid? projectId,
        Guid runId,
        bool countedOnly,
        CancellationToken cancellationToken)
    {
        var rows = await db.QueryAsync<ScheduledReportRow>(
            ReportReadStateSql.SelectScheduledReports,
            new
            {
                org_id = orgId,
                project_id = projectId,
                run_id = runId,
                max_rows = FreezeRequest.MaxReadyArtifacts + 1,
                counted_only = countedOnly,
            },
            cancellationToken).ConfigureAwait(false);

        // A truncated read could hide an unread report, so a run above the cap is refused as the freeze refuses it.
        return rows.Count > FreezeRequest.MaxReadyArtifacts
            ? throw new InvalidOperationException(
                $"run {runId} has more than {FreezeRequest.MaxReadyArtifacts} scheduled reports; nothing was decided.")
            : Of(rows);
    }

    /// <summary>
    /// The unread reports of rows given in completion order. A later report of the same execution and attempt that was
    /// read with at least one mapped case replaces one earlier unread report, the nearest one: two broken uploads and
    /// one good one still leave one missing. A report still being parsed is never replaced.
    /// </summary>
    internal static IReadOnlyList<UnreadReport> Of(IReadOnlyList<ScheduledReportRow> rows)
    {
        List<UnreadReport>? unread = null;
        Dictionary<(string ExecutionKey, int AttemptNo), Stack<int>>? replaceable = null;

        foreach (var row in rows)
        {
            var reason = ReasonOf(row);
            var slot = (row.ExecutionKey, row.AttemptNo);

            if (reason is null)
            {
                if (row.MappedCases && replaceable is not null && replaceable.TryGetValue(slot, out var earlier)
                    && earlier.TryPop(out var index))
                {
                    unread![index] = unread[index] with { ReplacedBy = row.ArtifactId };
                }

                continue;
            }

            unread ??= [];
            unread.Add(new UnreadReport(row.ArtifactId, row.ExecutionKey, row.AttemptNo, reason, ReplacedBy: null));

            if (reason != UnreadReportReasons.Pending)
            {
                replaceable ??= [];
                if (!replaceable.TryGetValue(slot, out var stack))
                {
                    replaceable.Add(slot, stack = new Stack<int>());
                }

                stack.Push(unread.Count - 1);
            }
        }

        return unread ?? (IReadOnlyList<UnreadReport>)[];
    }

    // A producer named on purpose that has no parser, and an HTML page nobody named, never carried results. Every other
    // `unsupported` verdict may hide failures: an unnamed or unclear XML or JSON report is unread.
    private static string? ReasonOf(ScheduledReportRow row) => row switch
    {
        { Pending: true } => UnreadReportReasons.Pending,
        { Rejected: true } => UnreadReportReasons.Rejected,
        { Read: true } or { NamedUnsupported: true } => null,
        { UnsupportedReason: UnreadReportReasons.ProducerUnknown, Html: true } => null,
        { UnsupportedReason: { } reason } => reason,
        { Malformed: true } => UnreadReportReasons.Malformed,
        { GaveUp: true } => UnreadReportReasons.GaveUp,
        _ => UnreadReportReasons.Skipped,
    };
}
