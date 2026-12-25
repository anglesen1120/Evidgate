using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>The job and lease words of the database, and the refusals of the two agent routes.</summary>
internal static class JobRules
{
    internal const string Queued = "queued";
    internal const string Leased = "leased";
    internal const string Running = "running";
    internal const string Finished = "finished";
    internal const string Lost = "lost";
    internal const string Unschedulable = "unschedulable";
    internal const string Canceled = "canceled";

    internal const string LeaseActive = "active";
    internal const string LeaseCompleted = "completed";

    /// <summary>The one document version this server can hand to an agent.</summary>
    internal const int SpecSchemaVersion = 1;

    internal static Error NotAnAgent { get; } = Error.Forbidden("only an agent may use this route");

    /// <summary>One answer for an unknown job and for a job of another pool or organization.</summary>
    internal static Error NotFound { get; } = Error.NotFound("the job does not exist");

    internal static Error StaleLease { get; } =
        Error.Conflict(ApiErrorCode.StaleLease, "the lease is no longer yours; stop the job");

    internal static Error JobFinished { get; } =
        Error.Conflict(ApiErrorCode.JobFinished, "the job is finished or canceled; stop the job");
}
