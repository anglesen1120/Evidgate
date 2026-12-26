using Npgsql;
using Xunit;

namespace Migrator.IntegrationTests;

/// <summary>One organization with a queued agent job in a pool, on a queued run.</summary>
internal sealed record SeededAgentJob(Guid Org, Guid Project, Guid Run, Guid Pool, Guid Job);

/// <summary>The rows the job and lease migration tests stand on, written by the migration role.</summary>
internal static class HostedJobSeed
{
    private const string Hash = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    internal static async Task<SeededAgentJob> AgentJobAsync(string connectionString)
    {
        var org = Guid.CreateVersion7();
        var project = Guid.CreateVersion7();
        var suite = Guid.CreateVersion7();
        var suiteRevision = Guid.CreateVersion7();
        var environment = Guid.CreateVersion7();
        var environmentRevision = Guid.CreateVersion7();
        var manifest = Guid.CreateVersion7();
        var pool = Guid.CreateVersion7();
        var run = Guid.CreateVersion7();
        var job = Guid.CreateVersion7();
        var orgSlug = $"m-{org.ToString("N")[^18..]}";
        var projectSlug = $"p-{project.ToString("N")[^18..]}";
        var suiteSlug = $"s-{suite.ToString("N")[^18..]}";
        await ExecuteAsync(
            connectionString,
            $$"""
             insert into public.organization (id, name, slug) values ('{{org:D}}', 'Migrator', '{{orgSlug}}');
             insert into public.project (id, org_id, name, slug) values ('{{project:D}}', '{{org:D}}', 'Project', '{{projectSlug}}');
             insert into public.suite (id, org_id, project_id, name, slug) values ('{{suite:D}}', '{{org:D}}', '{{project:D}}', 'Suite', '{{suiteSlug}}');
             insert into public.suite_revision (id, org_id, suite_id, revision_no, revision_hash, shard_strategy, retry_policy)
               values ('{{suiteRevision:D}}', '{{org:D}}', '{{suite:D}}', 1, '{{Hash}}', '{}'::jsonb, '{}'::jsonb);
             insert into public.environment (id, org_id, project_id, environment_key, name)
               values ('{{environment:D}}', '{{org:D}}', '{{project:D}}', 'staging', 'Staging');
             insert into public.environment_revision (id, org_id, project_id, environment_id, revision_no, base_urls, dependency_versions, revision_hash, created_by)
               values ('{{environmentRevision:D}}', '{{org:D}}', '{{project:D}}', '{{environment:D}}', 1, '{}'::jsonb, '{}'::jsonb, '{{Hash}}', 'test');
             insert into public.manifest (id, org_id, project_id, manifest_hash, schema_version, suite_revision_id, environment_revision_id, shard_plan, matrix, env_needs, planned_count, document, verified_by)
               values ('{{manifest:D}}', '{{org:D}}', '{{project:D}}', '{{Hash}}', 1, '{{suiteRevision:D}}', '{{environmentRevision:D}}', '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, 0, '{}'::jsonb, 'test');
             insert into public.agent_pool (id, org_id, pool_key, concurrency_cap, capability)
               values ('{{pool:D}}', '{{org:D}}', 'migrator-pool', 10, '{}'::jsonb);
             insert into public.run (id, org_id, project_id, manifest_id, suite_revision_id, environment_revision_id, purpose, state, collection_deadline_at, late_window_minutes)
               values ('{{run:D}}', '{{org:D}}', '{{project:D}}', '{{manifest:D}}', '{{suiteRevision:D}}', '{{environmentRevision:D}}', 'regular', 'queued', now() + interval '1 hour', 60);
             """);
        await ExecuteAsync(connectionString, InsertJob(job, org, run, "shard-1", null, $"'{pool:D}'"));
        return new SeededAgentJob(org, project, run, pool, job);
    }

    /// <summary><paramref name="executor"/> null leaves the column out, so the statement also runs before it exists.</summary>
    internal static string InsertJob(Guid job, Guid org, Guid run, string shard, string? executor, string pool)
    {
        var executorColumn = executor is null ? string.Empty : ", executor";
        var executorValue = executor is null ? string.Empty : $", '{executor}'";
        return "insert into public.job (id, org_id, run_id, shard_id, pool_id, capability_requirement, job_spec_hash, "
            + $"side_effecting, run_namespace, state, epoch, queue_timeout_at, attempt_count{executorColumn}) "
            + $"values ('{job:D}', '{org:D}', '{run:D}', '{shard}', {pool}, '{{}}'::jsonb, "
            + $"'sha256:{new string('d', 64)}', false, 'run-ns', 'queued', 0, now() + interval '1 hour', 1{executorValue})";
    }

    /// <summary>A live agent identity of the job's pool.</summary>
    internal static async Task<Guid> ServiceIdentityAsync(string connectionString, SeededAgentJob seeded)
    {
        var membership = Guid.CreateVersion7();
        var identity = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            $"""
             insert into public.membership (id, org_id, invited_email, status)
               values ('{membership:D}', '{seeded.Org:D}', 'agent-{identity:N}@example.test', 'active');
             insert into public.service_identity (id, org_id, pool_id, name, public_key, expires_at, created_by)
               values ('{identity:D}', '{seeded.Org:D}', '{seeded.Pool:D}', 'agent', decode(repeat('00', 91), 'hex'),
                       now() + interval '1 day', '{membership:D}');
             """);
        return identity;
    }

    /// <summary>A live hosted worker and the operator that created it.</summary>
    internal static async Task<Guid> HostedWorkerAsync(string connectionString)
    {
        var operatorId = Guid.CreateVersion7();
        var worker = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            $"""
             insert into public.platform_operator (id, issuer, subject)
               values ('{operatorId:D}', 'https://issuer.example.test', 'seed-{operatorId:N}');
             insert into public.hosted_worker (id, name, public_key, expires_at, created_by)
               values ('{worker:D}', 'worker', decode(repeat('00', 91), 'hex'), now() + interval '1 day', '{operatorId:D}');
             """);
        return worker;
    }

    /// <summary>Opens the platform switch, which a fresh database leaves closed.</summary>
    internal static Task OpenSwitchAsync(string connectionString)
    {
        var operatorId = Guid.CreateVersion7();
        return ExecuteAsync(
            connectionString,
            $"""
             insert into public.platform_operator (id, issuer, subject)
               values ('{operatorId:D}', 'https://issuer.example.test', 'seed-{operatorId:N}');
             insert into public.hosted_execution_switch (scope, is_open, reason, set_by)
               values ('platform', true, 'test setup', '{operatorId:D}');
             """);
    }

    internal static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>One statement as the application role inside <paramref name="org"/>; returns the rows it touched.</summary>
    internal static async Task<int> ExecuteInTenantAsync(string appConnectionString, Guid org, string sql)
    {
        var token = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(appConnectionString);
        await connection.OpenAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using (var tenant = new NpgsqlCommand(
            "select set_config('evidgate.org_id', @org, true)", connection, transaction))
        {
            tenant.Parameters.AddWithValue("org", org.ToString("D"));
            await tenant.ExecuteNonQueryAsync(token);
        }

        await using var command = new NpgsqlCommand(sql, connection, transaction);
        var rows = await command.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
        return rows;
    }
}
