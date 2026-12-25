using System.Text;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Evidgate.Modules.Ingestion.Contracts;
using Evidgate.Modules.Orchestrator.Application.Manifests;
using Evidgate.Modules.Orchestrator.Application.Releases;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Domain;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

namespace Evidgate.Modules.Orchestrator.Application.Jobs;

/// <summary>What a run declares that decides whether a pool can run it and how its job document is built.</summary>
/// <param name="ForkNotRuledOut">
/// True unless the run states <c>is_fork: false</c>; an omitted member is not proof the code is not a fork's.
/// A rerun passes the parent's stored value.
/// </param>
internal sealed record AgentRunRunFacts(
    bool ForkNotRuledOut,
    string? HeadSha,
    string Components,
    TimeSpan CollectionTimeout,
    int ShardCount);

/// <summary>A resolved pool and the job document parts the run pins.</summary>
internal sealed record AgentRunPlan(
    Guid PoolId,
    ExecutionProfile Profile,
    string Commit,
    string BuildDigest,
    string CapabilityRequirement);

/// <summary>
/// Enqueue of an agent job: resolve the run's pool and the job it needs before any write, then write the job
/// document and the queued job row in the run's tenant transaction. Every refusal is a <see cref="Result"/> and
/// leaves no row.
/// </summary>
internal sealed class AgentRunJobs(ITenantDb db, ICapabilityReader capabilities, IJobSpecWriter jobSpecs)
{
    /// <summary>Resolves the pool a create named by key; a refusal writes nothing.</summary>
    internal ValueTask<Result<AgentRunPlan>> ResolveByKeyAsync(
        Guid orgId,
        Guid projectId,
        string poolKey,
        AgentRunRunFacts facts,
        CancellationToken cancellationToken) =>
        ResolveAsync(
            AgentRunSql.PoolByKey,
            new { org_id = orgId, project_id = projectId, pool_key = poolKey },
            facts,
            cancellationToken);

    /// <summary>Resolves the pool a rerun's source job ran on; the same refusals and no row lock.</summary>
    internal ValueTask<Result<AgentRunPlan>> ResolveByPoolIdAsync(
        Guid orgId,
        Guid projectId,
        Guid poolId,
        AgentRunRunFacts facts,
        CancellationToken cancellationToken) =>
        ResolveAsync(
            AgentRunSql.PoolById,
            new { org_id = orgId, project_id = projectId, pool_id = poolId },
            facts,
            cancellationToken);

    /// <summary>
    /// Writes the job document through <see cref="IJobSpecWriter"/> and inserts the queued job row for
    /// <paramref name="runId"/>. The caller invokes this after the run row exists and inside its transaction, so a
    /// document refusal rolls the run back.
    /// </summary>
    internal async ValueTask<Result> EnqueueAsync(
        Guid orgId,
        Guid runId,
        Guid suiteRevisionId,
        Guid environmentRevisionId,
        AgentRunPlan plan,
        CancellationToken cancellationToken)
    {
        var spec = plan.Profile.ToJobSpec(
            runId, plan.Commit, suiteRevisionId, plan.BuildDigest, environmentRevisionId);
        var stored = await jobSpecs.WriteAsync(runId, spec, cancellationToken).ConfigureAwait(false);
        if (!stored.IsSuccess)
        {
            return Result.Failure(stored.Error!);
        }

        var inserted = await db.ExecuteAsync(
            AgentRunSql.InsertJob,
            new
            {
                id = Guid.CreateVersion7(),
                org_id = orgId,
                run_id = runId,
                pool_id = plan.PoolId,
                capability_requirement = plan.CapabilityRequirement,
                job_spec_hash = stored.Value,
                side_effecting = plan.Profile.SideEffecting,
                run_namespace = JobSpec.NamespaceOf(runId),
                queue_timeout_s = plan.Profile.QueueTimeoutS,
            },
            cancellationToken).ConfigureAwait(false);
        return inserted == 1
            ? Result.Success()
            : Result.Failure(OrchestratorErrors.RunNotFound);
    }

    private async ValueTask<Result<AgentRunPlan>> ResolveAsync(
        string sql,
        object args,
        AgentRunRunFacts facts,
        CancellationToken cancellationToken)
    {
        var pool = await db.QuerySingleOrDefaultAsync<AgentPoolRow>(sql, args, cancellationToken)
            .ConfigureAwait(false);
        if (pool is null)
        {
            return Result.Failure<AgentRunPlan>(AgentRunErrors.PoolUnknown);
        }

        // Before the project check: a pool without a profile lists no project, and its admin needs to hear why.
        if (pool.ExecutionProfile is null)
        {
            return Result.Failure<AgentRunPlan>(AgentRunErrors.NoProfile);
        }

        if (!pool.ProjectListed)
        {
            return Result.Failure<AgentRunPlan>(AgentRunErrors.PoolUnknown);
        }

        // Written through the validating pool routes only, so it always reads.
        var profile = JobSpecCodec.Read<ExecutionProfile>(Encoding.UTF8.GetBytes(pool.ExecutionProfile))!;
        if (ReadCapability(pool.Capability) is not { } capability)
        {
            return Result.Failure<AgentRunPlan>(AgentRunErrors.ProtocolMajorUnsupported);
        }

        var requirement = profile.ToRequirement(ServerProtocol.Current.SupportedMajors.First());
        if (CapabilityMatcher.FirstUnmet(requirement, pool.State, capability) is { } clause)
        {
            return Result.Failure<AgentRunPlan>(
                clause == CapabilityClause.ProtocolMajor
                    ? AgentRunErrors.ProtocolMajorUnsupported
                    : AgentRunErrors.Unmatched(JobRules.ClauseName(clause)));
        }

        var (digest, refusal) = CheckRun(facts, profile);
        if (refusal is not null)
        {
            return Result.Failure<AgentRunPlan>(refusal);
        }

        return Result.Success(new AgentRunPlan(
            pool.Id,
            profile,
            facts.HeadSha!,
            digest!,
            JobSpecCodec.Write(requirement)));
    }

    /// <summary>The build digest of a run the pool's profile can execute, or why the run cannot be given to agents.</summary>
    private static (string? Digest, Error? Error) CheckRun(AgentRunRunFacts facts, ExecutionProfile profile)
    {
        if (facts.ForkNotRuledOut)
        {
            return (null, AgentRunErrors.Fork);
        }

        if (string.IsNullOrEmpty(facts.HeadSha))
        {
            return (null, AgentRunErrors.CommitRequired);
        }

        var (digest, digestError) = ResolveDigest(facts.Components);
        if (digestError is not null)
        {
            return (null, digestError);
        }

        if (TimeSpan.FromSeconds(profile.ExecutionTimeoutS) > facts.CollectionTimeout)
        {
            return (null, AgentRunErrors.TimeoutTooLong);
        }

        return facts.ShardCount > 1 ? (null, AgentRunErrors.ShardsUnsupported) : (digest, null);
    }

    /// <summary>The stored capability as the ingestion reader binds it; null is any refusal, reported as a protocol refusal.</summary>
    private CapabilityDocument? ReadCapability(string json)
    {
        using var document = JsonDocument.Parse(json);
        var read = capabilities.Read(document.RootElement, AgentRunErrors.PoolKeyPath);
        return read.IsSuccess ? read.Value : null;
    }

    /// <summary>The distinct sha256 digests among a run's components; a job document pins the build only when there is one.</summary>
    internal static HashSet<string> BuildDigests(string components)
    {
        var distinct = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in ReleaseMatch.ParseRunComponents(components).Values)
        {
            if (DigestShape.IsSha256(value))
            {
                distinct.Add(value);
            }
        }

        return distinct;
    }

    /// <summary>The one distinct sha256 digest among the components, or the refusal that names none of them.</summary>
    private static (string? Digest, Error? Error) ResolveDigest(string components)
    {
        var distinct = BuildDigests(components);

        return distinct.Count switch
        {
            0 => (null, AgentRunErrors.BuildRequired),
            1 => (distinct.First(), null),
            _ => (null, AgentRunErrors.BuildAmbiguous(distinct.Count)),
        };
    }
}
