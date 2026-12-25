using System.Globalization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>The refusals of an agent job enqueue; none carries a profile or component value.</summary>
internal static class AgentRunErrors
{
    /// <summary>The JSON Pointer the caller can act on for every pool refusal.</summary>
    internal const string PoolKeyPath = "/agent/pool_key";

    internal const string InvalidValue = "invalid_value";

    private const string PoolUnknownCode = "agent_pool_unknown";
    private const string NoProfileCode = "agent_pool_no_profile";
    private const string UnmatchedCode = "agent_pool_unmatched";
    private const string ForkCode = "agent_run_fork";
    private const string CommitRequiredCode = "agent_run_commit_required";
    private const string BuildRequiredCode = "agent_run_build_required";
    private const string BuildAmbiguousCode = "agent_run_build_ambiguous";
    private const string TimeoutTooLongCode = "agent_run_timeout_too_long";
    private const string ShardsUnsupportedCode = "agent_run_shards_unsupported";
    private const string RerunScopeCode = "agent_run_rerun_scope";

    /// <summary>
    /// 422 <c>agent_pool_unknown</c>: no pool of the organization with that key (or id) takes runs of the project.
    /// An unknown overflow key, another organization's, a pool of a sibling project and a pool that no longer
    /// exists answer alike.
    /// </summary>
    internal static Error PoolUnknown => Error.Unprocessable(
        PoolUnknownCode,
        "no agent pool with that key takes runs of this project");

    /// <summary>422 <c>agent_pool_no_profile</c>: the pool exists but stores no execution profile.</summary>
    internal static Error NoProfile => Error.Unprocessable(
        NoProfileCode,
        "the agent pool has no execution profile");

    /// <summary>422 <c>agent_pool_unmatched</c>: the pool cannot run the profile's job; the reason names the first clause.</summary>
    internal static Error Unmatched(string reason) => Error.Unprocessable(
        UnmatchedCode,
        "the agent pool cannot run the profile's job",
        [new ErrorDetail(PoolKeyPath, reason)]);

    /// <summary>422 <c>unsupported_protocol_major</c>: the stored capability or requirement speaks another protocol major.</summary>
    internal static Error ProtocolMajorUnsupported => Error.Unprocessable(
        ApiErrorCode.UnsupportedProtocolMajor,
        "the agent pool's protocol major is not supported",
        [new ErrorDetail(PoolKeyPath, "protocol_major")]);

    /// <summary>
    /// 422 <c>agent_run_fork</c>: fork code never runs on customer agents, so the run must rule a fork out by stating
    /// <c>ref.is_fork: false</c>; an omitted member and <c>true</c> are refused alike.
    /// </summary>
    internal static Error Fork => Error.Unprocessable(
        ForkCode,
        "an agent run must state ref.is_fork: false; a fork run does not run on customer agents",
        [new ErrorDetail("/ref/is_fork", "required")]);

    /// <summary>422 <c>agent_run_commit_required</c>: the run must declare the commit to check out.</summary>
    internal static Error CommitRequired => Error.Unprocessable(
        CommitRequiredCode,
        "an agent run requires ref.head_sha",
        [new ErrorDetail("/ref/head_sha", "required")]);

    /// <summary>422 <c>agent_run_build_required</c>: no sha256 digest exists among the run's components.</summary>
    internal static Error BuildRequired => Error.Unprocessable(
        BuildRequiredCode,
        "an agent run requires one sha256 build digest among its components",
        [new ErrorDetail("/components", "required")]);

    /// <summary>
    /// 422 <c>agent_run_build_ambiguous</c>: more than one distinct sha256 digest exists, so no digest is chosen.
    /// The message names how many were found and never one of them.
    /// </summary>
    internal static Error BuildAmbiguous(int distinct) => Error.Unprocessable(
        BuildAmbiguousCode,
        string.Create(
            CultureInfo.InvariantCulture,
            $"the run's components carry {distinct} distinct sha256 build digests; exactly one is required"),
        [new ErrorDetail("/components", "ambiguous")]);

    /// <summary>422 <c>agent_run_timeout_too_long</c>: the profile would execute longer than the run collects.</summary>
    internal static Error TimeoutTooLong => Error.Unprocessable(
        TimeoutTooLongCode,
        "the profile's execution_timeout_s is longer than the run's collection timeout",
        [new ErrorDetail("/execution_timeout_s", InvalidValue)]);

    /// <summary>422 <c>agent_run_shards_unsupported</c>: the manifest plans more than the one shard an agent run takes.</summary>
    internal static Error ShardsUnsupported => Error.Unprocessable(
        ShardsUnsupportedCode,
        "an agent run supports a manifest with one shard only",
        [new ErrorDetail("/shard_plan/shards", InvalidValue)]);

    /// <summary>422 <c>agent_run_rerun_scope</c>: only a full rerun of an agent run is possible.</summary>
    internal static Error RerunScope => Error.Unprocessable(
        RerunScopeCode,
        "a rerun of an agent run supports only rerun_scope full");
}
