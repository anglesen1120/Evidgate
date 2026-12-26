using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Orchestrator.Domain;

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

    /// <summary>
    /// The closed list of why a finished job ended, as the agent reports it: the same eight words the database
    /// accepts in <c>job.finish_reason</c>. The code decides nothing about the run.
    /// </summary>
    internal static readonly IReadOnlyList<string> FinishReasons =
    [
        "completed", "tests_failed", "jobspec_invalid", "secret_unavailable",
        "setup_failed", "limit_reached", "artifact_policy", "runner_error",
    ];

    /// <summary>The one document version this server can hand to an agent.</summary>
    internal const int SpecSchemaVersion = 1;

    internal static Error NotAnAgent { get; } = Error.Forbidden("only an agent may use this route");

    internal static Error JobFinished { get; } =
        Error.Conflict(ApiErrorCode.JobFinished, "the job is finished or canceled; stop the job");

    /// <summary>The audit reason of a job set aside because its stored requirement cannot be read.</summary>
    internal const string RequirementUnreadable = "requirement_unreadable";

    /// <summary>The audit reason of a job set aside because its pool has no execution profile any more.</summary>
    internal const string ProfileRemoved = "profile_removed";

    /// <summary>The audit reason of a job set aside because its run's project left the pool's project list.</summary>
    internal const string ProjectRemoved = "project_removed";

    /// <summary>The audit reason of a job set aside because no producer slot exists for its shard.</summary>
    internal const string SlotMissing = "slot_missing";

    /// <summary>The audit reason of a hosted job set aside because a site it may reach was removed.</summary>
    internal const string OriginRemoved = "origin_removed";

    /// <summary>The audit reason of a hosted job set aside because its script was retired or is not the pinned one.</summary>
    internal const string ScriptRetired = "script_retired";

    internal static Error NotAHostedWorker { get; } = Error.Forbidden("only a hosted worker may use this route");

    /// <summary>The clause's wire name: the closed vocabulary an unschedulable job's audit reason uses.</summary>
    internal static string ClauseName(CapabilityClause clause) => clause switch
    {
        CapabilityClause.PoolDisabled => "pool_disabled",
        CapabilityClause.IngestOnly => "ingest_only",
        CapabilityClause.ProtocolMajor => "protocol_major",
        CapabilityClause.EngineFamily => "engine_family",
        CapabilityClause.EngineVersion => "engine_version",
        CapabilityClause.Platform => "platform",
        CapabilityClause.Cancel => "cancel",
        _ => throw new ArgumentOutOfRangeException(nameof(clause), clause, "unknown capability clause"),
    };
}
