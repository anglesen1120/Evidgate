using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Domain.Events;

namespace Evidgate.Modules.Ingestion.Application.Commands;

/// <summary>
/// The lease-holder half of the batch ingest: an agent or hosted job token writes to a run only through a job of that
/// run whose lease it holds or held. Its project always comes from the job, never from the caller, and a job it
/// never held answers exactly like a job that does not exist.
/// </summary>
internal sealed partial class IngestEventBatchHandler
{
    /// <summary>
    /// The job the batch writes through, or null for a caller that leases no jobs. The holder's job lookup and lease
    /// checks run before any run row is read, so a caller outside the lease learns nothing about the run.
    /// </summary>
    private async ValueTask<Result<AgentJob?>> ResolveJobAsync(
        IngestEventBatch command,
        JobHolder? holder,
        IReadOnlyList<ParsedEvent> events,
        CancellationToken cancellationToken)
    {
        if (holder is null)
        {
            return RefuseNonAgentJob(events) is { } named
                ? Result.Failure<AgentJob?>(named)
                : Result.Success<AgentJob?>(null);
        }

        if (RequireAgentJob(events, out var jobId) is { } malformed)
        {
            return Result.Failure<AgentJob?>(malformed);
        }

        var job = await jobs.FindByIdAsync(holder, command.RunId, jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return Result.Failure<AgentJob?>(AgentJobErrors.NotFound);
        }

        if (RefusesStale(holder, job))
        {
            return Result.Failure<AgentJob?>(AgentJobErrors.StaleLease);
        }

        return CheckHeldJob(events, job) is { } unheld
            ? Result.Failure<AgentJob?>(unheld)
            : Result.Success<AgentJob?>(job);
    }

    // An agent's stale evidence is kept and counts for nothing; Evidgate's own worker is told to stop and writes no row.
    private static bool RefusesStale(JobHolder holder, AgentJob job) =>
        holder.Hosted is not null && job.LiveEpoch is null;

    /// <summary>Every agent event names a job_id and an epoch, and one batch names one job.</summary>
    private static Error? RequireAgentJob(IReadOnlyList<ParsedEvent> events, out Guid jobId)
    {
        jobId = default;
        var details = new List<ErrorDetail>();
        foreach (var e in events)
        {
            if (e.JobId is null)
            {
                details.Add(new ErrorDetail($"/events/{e.Index}/job_id", "required", e.Index));
            }

            if (e.Epoch is null)
            {
                details.Add(new ErrorDetail($"/events/{e.Index}/epoch", "required", e.Index));
            }
        }

        if (details.Count > 0)
        {
            return Error.Unprocessable(
                ApiErrorCode.EventInvalid,
                "an agent batch names the job_id and epoch of the lease that sends it",
                details);
        }

        var named = events[0].JobId!.Value;
        jobId = named;
        var mixed = events.FirstOrDefault(e => e.JobId != named);
        return mixed is null
            ? null
            : Error.Unprocessable(
                ApiErrorCode.EventInvalid,
                "an agent batch names one job",
                [new ErrorDetail($"/events/{mixed.Index}/job_id", "mixed_job_id", mixed.Index)]);
    }

    /// <summary>Only an agent can hold a lease, so a CI, session or API caller naming a job_id is refused.</summary>
    private static Error? RefuseNonAgentJob(IReadOnlyList<ParsedEvent> events)
    {
        var named = events.Where(e => e.JobId is not null).ToList();
        return named.Count == 0
            ? null
            : Error.Unprocessable(
                ApiErrorCode.EventInvalid,
                "only an agent token names a job_id",
                [.. named.Select(e => new ErrorDetail($"/events/{e.Index}/job_id", "not_allowed", e.Index))]);
    }

    /// <summary>
    /// The lease facts the job row answers without a lock: every event names an epoch this identity held on the
    /// job, and the batch's producer is the job's own shard. Anything else refuses the whole batch.
    /// </summary>
    private static Error? CheckHeldJob(IReadOnlyList<ParsedEvent> events, AgentJob job)
    {
        var details = new List<ErrorDetail>();
        foreach (var e in events)
        {
            if (e.Epoch is not { } epoch || !job.HeldEpochs.Any(held => held == epoch))
            {
                details.Add(new ErrorDetail($"/events/{e.Index}/epoch", "epoch_not_held", e.Index));
            }

            if (!string.Equals(e.ProducerId, job.ShardId, StringComparison.Ordinal))
            {
                details.Add(new ErrorDetail($"/events/{e.Index}/producer_id", "producer_not_job_shard", e.Index));
            }
        }

        return details.Count == 0
            ? null
            : Error.Unprocessable(
                ApiErrorCode.EventInvalid,
                "the batch names an epoch or producer that is not the lease this identity holds",
                details);
    }

    /// <summary>
    /// An agent event is stale when its epoch is not the job's live epoch (re-read under the job row's lock); its
    /// evidence is stored but counts for nothing. A CI batch passes no job and its stale flag stays the SQL rule.
    /// </summary>
    private static bool IsStaleRow(ParsedEvent e, AgentJob? job) =>
        job is not null && !(job.LiveEpoch is { } live && e.Epoch == live);
}
