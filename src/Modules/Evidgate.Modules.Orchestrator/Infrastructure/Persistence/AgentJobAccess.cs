using System.Data;
using Dapper;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Npgsql;
using NpgsqlTypes;

namespace Evidgate.Modules.Orchestrator.Infrastructure.Persistence;

/// <summary>
/// <see cref="IAgentJobAccess"/> over <c>job</c> and <c>job_lease</c>. Every statement runs on the ambient tenant
/// transaction and names the organization as well as relying on row level security.
/// </summary>
internal sealed class AgentJobAccess(ITenantDb db, ITenantScopeAccessor scopes) : IAgentJobAccess
{
    /// <summary>
    /// One row per lease this identity has held on the matching jobs. A lease is live only while it is active,
    /// unexpired and of the job's own epoch.
    /// </summary>
    private const string Held = """
        select j.id as "JobId", r.project_id as "ProjectId", j.shard_id as "ShardId", j.attempt_count as "Attempt",
               l.epoch as "Epoch",
               l.outcome = 'active' and l.expires_at > now() and l.epoch = j.epoch as "Live"
          from public.job j
          join public.run r on r.org_id = j.org_id and r.id = j.run_id
          join public.job_lease l on l.org_id = j.org_id and l.job_id = j.id
         where j.org_id = @org_id and j.run_id = @run_id and l.service_identity_id = @identity_id

        """;

    private const string HeldById = Held + "and j.id = @job_id";

    private const string HeldByShard = Held + "and j.shard_id = @shard_id";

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
        Guid identityId,
        Guid runId,
        Guid jobId,
        CancellationToken cancellationToken) =>
        ReadAsync(
            HeldById,
            new { org_id = scopes.Require().OrgId, run_id = runId, identity_id = identityId, job_id = jobId },
            cancellationToken);

    public ValueTask<AgentJob?> FindByShardAsync(
        Guid identityId,
        Guid runId,
        string shardId,
        CancellationToken cancellationToken) =>
        ReadAsync(
            HeldByShard,
            new { org_id = scopes.Require().OrgId, run_id = runId, identity_id = identityId, shard_id = shardId },
            cancellationToken);

    public async ValueTask<AgentJob?> LockAsync(
        Guid identityId,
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
            : await FindByIdAsync(identityId, runId, jobId, cancellationToken).ConfigureAwait(false);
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
        parameters.Add("keys", new KeyArray([.. executionKeys]));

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

    /// <summary>A <c>text[]</c> parameter: the tenant read path's <c>string[]</c> handler only reads.</summary>
    private sealed class KeyArray(string[] values) : SqlMapper.ICustomQueryParameter
    {
        public void AddParameter(IDbCommand command, string name)
        {
            var parameter = (NpgsqlParameter)command.CreateParameter();
            parameter.ParameterName = name;
            parameter.NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text;
            parameter.Value = values;
            command.Parameters.Add(parameter);
        }
    }
}
