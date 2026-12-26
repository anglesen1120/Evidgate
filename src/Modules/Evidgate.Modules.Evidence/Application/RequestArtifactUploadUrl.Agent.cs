using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Evidence.Domain;
using Evidgate.Modules.Orchestrator.Contracts;

namespace Evidgate.Modules.Evidence.Application;

/// <summary>
/// What the run and policy gates admitted for one upload-url: the run row with its stored capture document and the
/// effective sensitivity of the kind the mint persists.
/// </summary>
internal sealed record UploadPlan(RunPlanLookup Run, string? DefaultSensitivity);

/// <summary>
/// The lease-holder half of the upload-url handler: an agent or a hosted worker mints only through a job of the run
/// whose lease it holds or held, on the job's project, and only for an execution key planned in the job's own shard.
/// </summary>
internal sealed partial class RequestArtifactUploadUrlHandler
{
    /// <summary>The job of the run's shard this holder holds or held, or null for a caller that leases no jobs.</summary>
    private async ValueTask<Result<AgentJob?>> ResolveJobAsync(
        RequestArtifactUploadUrl command, JobHolder? holder, CancellationToken cancellationToken)
    {
        if (holder is null)
        {
            return Result.Success<AgentJob?>(null);
        }

        // The report parser records results for every planned execution of the run, which is wider than the one
        // shard an agent's lease covers: its results arrive as events only.
        if (command.Kind == ArtifactKind.RawReport)
        {
            return Result.Failure<AgentJob?>(EvidenceErrors.ReportNotForAgents);
        }

        var job = await jobs.FindByShardAsync(holder, command.RunId, command.ProducerId, cancellationToken).ConfigureAwait(false);
        return job is null
            ? Result.Failure<AgentJob?>(AgentJobErrors.NotFound)
            : Result.Success<AgentJob?>(job);
    }

    /// <summary>
    /// Shares the job row then reads its lease again (IAgentJobAccess.LockAsync): a lease that is no longer live
    /// answers 409 and an execution key planned in another shard answers 422, before any binding, mint or presign.
    /// </summary>
    private async ValueTask<Result<AgentJob?>> LockLeaseAsync(
        RequestArtifactUploadUrl command, JobHolder? holder, AgentJob? held, CancellationToken cancellationToken)
    {
        if (holder is null)
        {
            return Result.Success<AgentJob?>(null);
        }

        var job = await jobs.LockAsync(holder, command.RunId, held!.JobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return Result.Failure<AgentJob?>(AgentJobErrors.NotFound);
        }

        if (job.LiveEpoch is null)
        {
            return Result.Failure<AgentJob?>(AgentJobErrors.StaleLease);
        }

        // An agent mints only artifacts whose execution key is planned in its job's own shard.
        return await jobs.AllInShardAsync(command.RunId, job.ShardId, [command.ExecutionKey], cancellationToken).ConfigureAwait(false)
            ? Result.Success<AgentJob?>(job)
            : Result.Failure<AgentJob?>(Error.Unprocessable(
                ApiErrorCode.UnknownExecutionKey,
                "the execution key is planned in a shard other than the job's",
                [new ErrorDetail("/execution_key", "execution_key_other_shard")]));
    }
}
