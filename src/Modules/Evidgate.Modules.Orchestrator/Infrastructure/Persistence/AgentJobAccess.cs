using Dapper;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// <see cref="IAgentJobAccess"/> over <c>job</c> and <c>job_lease</c>. Every statement runs on the ambient tenant
/// transaction and names the organization as well as relying on row level security.
/// </summary>
internal sealed class AgentJobAccess(ITenantDb db, ITenantScopeAccessor scopes) : IAgentJobAccess
{
    /// <summary>
    /// One row per lease the holder has held on the matching jobs. A lease is live only while it is active,
    /// unexpired and of the job's own epoch.
    /// </summary>
    private const string Held = """
        select j.id as "JobId", r.project_id as "ProjectId", j.shard_id as "ShardId", j.attempt_count as "Attempt",
               l.epoch as "Epoch",
               l.outcome = 'active' and l.expires_at > now() and l.epoch = j.epoch as "Live"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
          join public.job_lease l on l.org_id = j.org_id and l.job_id = j.id
         where j.org_id = @org_id and j.run_id = @run_id

        """;

    private const string HeldByAgent = Held + "and l.service_identity_id = @identity_id\n";

    // A hosted token is one job's and one epoch's: no other job or lease of the same worker answers it.
    private const string HeldByWorker =
        Held + "and l.hosted_worker_id = @worker_id and j.id = @bound_job and l.epoch = @bound_epoch\n";

    private const string AgentById = HeldByAgent + "and j.id = @job_id";

    private const string AgentByShard = HeldByAgent + "and j.shard_id = @shard_id";

    private const string WorkerById = HeldByWorker + "and j.id = @job_id";

    private const string WorkerByShard = HeldByWorker + "and j.shard_id = @shard_id";

    private const string ShareJob = """
        select j.id from public.job j
         where j.org_id = @org_id and j.run_id = @run_id and j.id = @job_id
           for share of j
        """;

    private const string OtherShard = """
        select exists (
            select 1 from public.planned_execution pe
             where pe.org_id = @org_id and pe.run_id = @run_id
               and pe.execution_key = any(@keys) and pe.shard_id <> @shard_id)
        """;

    public ValueTask<AgentJob?> FindByIdAsync(
        JobHolder holder,
        Guid runId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holder);
        var org = scopes.Require().OrgId;
        if (holder.Hosted is not { } bound)
        {
            return ReadAsync(
                AgentById,
                new { org_id = org, run_id = runId, identity_id = holder.CredentialId, job_id = jobId },
                cancellationToken);
        }

        return bound.RunId != runId || bound.JobId != jobId
            ? ValueTask.FromResult<AgentJob?>(null)
            : ReadAsync(
                WorkerById,
                new
                {
                    org_id = org,
                    run_id = runId,
                    worker_id = holder.CredentialId,
                    bound_job = bound.JobId,
                    bound_epoch = bound.Epoch,
                    job_id = jobId,
                },
                cancellationToken);
    }

    public ValueTask<AgentJob?> FindByShardAsync(
        JobHolder holder,
        Guid runId,
        string shardId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(holder);
        var org = scopes.Require().OrgId;
        if (holder.Hosted is not { } bound)
        {
            return ReadAsync(
                AgentByShard,
                new { org_id = org, run_id = runId, identity_id = holder.CredentialId, shard_id = shardId },
                cancellationToken);
        }

        return bound.RunId != runId
            ? ValueTask.FromResult<AgentJob?>(null)
            : ReadAsync(
                WorkerByShard,
                new
                {
                    org_id = org,
                    run_id = runId,
                    worker_id = holder.CredentialId,
                    bound_job = bound.JobId,
                    bound_epoch = bound.Epoch,
                    shard_id = shardId,
                },
                cancellationToken);
    }

    public async ValueTask<AgentJob?> LockAsync(
        JobHolder holder,
        Guid runId,
        Guid jobId,
        CancellationToken cancellationToken)
    {
        var parameters = new { org_id = scopes.Require().OrgId, run_id = runId, job_id = jobId };

        // The lease is read in its own statement: one that shared the lock's snapshot could miss a claim that
        // committed while this transaction waited for the row.
        var locked = await db.QuerySingleOrDefaultAsync<Guid?>(ShareJob, parameters, cancellationToken)
            .ConfigureAwait(false);

        return locked is null
            ? null
            : await FindByIdAsync(holder, runId, jobId, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> AllInShardAsync(
        Guid runId,
        string shardId,
        IReadOnlyCollection<string> executionKeys,
        CancellationToken cancellationToken)
    {
        var parameters = new DynamicParameters();
        parameters.Add("org_id", scopes.Require().OrgId);
        parameters.Add("run_id", runId);
        parameters.Add("shard_id", shardId);
        parameters.Add("keys", new TextArrayParameter([.. executionKeys]));

        return !await db.ScalarAsync<bool>(OtherShard, parameters, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<AgentJob?> ReadAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        var rows = (await db.QueryAsync<HeldRow>(sql, parameters, cancellationToken).ConfigureAwait(false)).ToList();
        if (rows.Count == 0)
        {
            return null;
        }

        // A shard can have had several jobs: the one leased now wins, else the newest attempt.
        var chosen = rows.OrderByDescending(row => row.Live).ThenByDescending(row => row.Attempt).First();
        var leases = rows.Where(row => row.JobId == chosen.JobId).ToList();

        return new AgentJob(
            chosen.JobId,
            chosen.ProjectId,
            chosen.ShardId,
            [.. leases.Select(row => row.Epoch)],
            chosen.Live ? chosen.Epoch : null);
    }

    private sealed class HeldRow
    {
        public Guid JobId { get; set; }

        public Guid ProjectId { get; set; }

        public string ShardId { get; set; } = string.Empty;

        public int Attempt { get; set; }

        public int Epoch { get; set; }

        public bool Live { get; set; }
    }
}
