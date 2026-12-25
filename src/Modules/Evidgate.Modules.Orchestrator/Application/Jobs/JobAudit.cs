using System.Globalization;
using Evidgate.BuildingBlocks.Persistence.Audit;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>The audit entries of a job's life; a heartbeat that only extends a lease writes none.</summary>
internal static class JobAudit
{
    internal const string Claim = "job.claim";
    internal const string LeaseExpire = "job.lease_expire";
    internal const string Lose = "job.lose";
    internal const string Unschedulable = "job.unschedulable";
    internal const string Finish = "job.finish";
    internal const string Cancel = "job.cancel";

    /// <summary>
    /// The object of an entry about one job; <paramref name="state"/> is the state the job is left in and
    /// <paramref name="reason"/> the closed finish code, when one was given.
    /// </summary>
    internal static AuditObject Subject(
        Guid jobId, Guid runId, Guid projectId, string state, int? epoch = null, string? reason = null)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["run_id"] = runId.ToString("D"),
            ["state"] = state,
        };
        if (epoch is { } held)
        {
            metadata["epoch"] = held.ToString(CultureInfo.InvariantCulture);
        }

        if (reason is not null)
        {
            metadata["reason"] = reason;
        }

        return new AuditObject("job", jobId.ToString("D"), Metadata: metadata, ProjectId: projectId);
    }

    /// <summary>An ended lease: the holder is named, and the path that freed it (<c>claim</c> or <c>sweep</c>).</summary>
    internal static AuditObject Expired(
        Guid jobId, Guid runId, Guid projectId, string state, int epoch, Guid holderId, string source)
    {
        var subject = Subject(jobId, runId, projectId, state, epoch);
        var metadata = new Dictionary<string, string>(subject.Metadata!, StringComparer.Ordinal)
        {
            ["holder_id"] = holderId.ToString("D"),
            ["source"] = source,
        };
        return subject with { Metadata = metadata };
    }

    /// <summary>A job set aside before leasing, with the closed reason that unfitted it; never capability text.</summary>
    internal static AuditObject Unfitted(Guid jobId, Guid runId, Guid projectId, string reason)
    {
        var subject = Subject(jobId, runId, projectId, JobRules.Unschedulable);
        var metadata = new Dictionary<string, string>(subject.Metadata!, StringComparer.Ordinal)
        {
            ["reason"] = reason,
        };
        return subject with { Metadata = metadata };
    }

    /// <summary>Writes an entry beside the command's own, for a job the command moved on the way.</summary>
    internal static void Record(IAuditTrail audit, string action, AuditActor actor, AuditObject subject)
    {
        audit.Describe(subject);
        audit.Record(action, actor);
    }
}
