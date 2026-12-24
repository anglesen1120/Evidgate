using System.Globalization;
using System.Text.Json;

namespace Evidgate.Modules.Authoring.Contracts;

/// <summary>
/// The outbox event a close of a release-bound manual run writes, shared with its consumers so the two sides cannot
/// drift. The payload carries ids only.
/// </summary>
public static class ManualRunClosedContract
{
    /// <summary>The outbox task type: <c>authoring.manual_run.closed</c>.</summary>
    public const string OutboxTaskType = "authoring.manual_run.closed";

    /// <summary>The aggregate type of the outbox row.</summary>
    public const string AggregateType = "manual_run";

    /// <summary>The dedupe key of one run: a run closes once, so a repeat is one row.</summary>
    /// <param name="runId">The closed run.</param>
    public static string IdempotencyKey(Guid runId) =>
        string.Create(CultureInfo.InvariantCulture, $"authoring:manual_run:closed:{runId:D}");

    /// <summary>The payload of one close.</summary>
    /// <param name="releaseId">The release the run was bound to.</param>
    /// <param name="manualRunId">The closed run.</param>
    /// <param name="manualEvidenceRevisionId">The revision that froze it.</param>
    public static string PayloadJson(Guid releaseId, Guid manualRunId, Guid manualEvidenceRevisionId) =>
        JsonSerializer.Serialize(new
        {
            release_id = releaseId,
            manual_run_id = manualRunId,
            manual_evidence_revision_id = manualEvidenceRevisionId,
        });
}
