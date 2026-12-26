using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Shouldly;

namespace Tenancy.IntegrationTests;

/// <summary>The expired-lease sweep's world helpers: the handlers the Worker invokes and the audit and expiry reads.</summary>
internal sealed partial class JobLeaseWorld
{
    /// <summary>Builds the platform scan handler the way the maintenance task row resolves it.</summary>
    internal ExpiredLeaseSweepScanTaskHandler SweepHandler() =>
        new(
            new SweepRoleSource(_fixture, Database),
            Host.Services.GetRequiredService<ITaskQueueWriter>(),
            NullLogger<ExpiredLeaseSweepScanTaskHandler>.Instance);

    /// <summary>Builds the per-organization handler the way the Worker's tenant task row resolves it.</summary>
    internal ExpiredLeaseSweepOrgTaskHandler OrgSweepHandler() => OrgSweepHandler(Host.Services);

    internal static ExpiredLeaseSweepOrgTaskHandler OrgSweepHandler(IServiceProvider services) =>
        new(
            services.GetRequiredService<ITenantScopeFactory>(),
            services.GetRequiredService<ITenantDb>(),
            services.GetRequiredService<IAuditTrail>(),
            services.GetRequiredService<IOptions<JobLeaseOptions>>(),
            services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ExpiredLeaseSweepOrgTaskHandler>.Instance);

    /// <summary>
    /// Runs one scan fire and then every organization task it enqueued for that cycle, each with its own tenant,
    /// as the maintenance consumer would. One organization's failed task does not stop the other organizations;
    /// their failures are collected and thrown together.
    /// </summary>
    internal async Task SweepAsync(string? cycle = null)
    {
        var token = Token;
        cycle ??= Guid.NewGuid().ToString("N");
        await SweepHandler().HandleAsync(new ExpiredLeaseSweepPayload(cycle), null, token);
        var failures = new List<Exception>();
        foreach (var (organization, taskCycle) in await PendingOrgTasksAsync(cycle))
        {
            try
            {
                await OrgSweepHandler()
                    .HandleAsync(new ExpiredLeaseOrgPayload(taskCycle), organization, token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("expired lease sweep failed for one or more organizations", failures);
        }
    }

    /// <summary>The organization tasks the scan enqueued for one cycle, in organization order.</summary>
    internal async Task<List<(Guid Org, string Cycle)>> PendingOrgTasksAsync(string cycle)
    {
        await using var connection = new NpgsqlConnection(_fixture.OwnerConnectionString(Database));
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            """
            select org_id, payload->>'cycle' from public.task
             where task_type = @task_type and org_id is not null and payload->>'cycle' = @cycle
             order by org_id
            """,
            connection);
        command.Parameters.AddWithValue("task_type", ExpiredLeaseSweeps.OrgTaskType);
        command.Parameters.AddWithValue("cycle", cycle);

        var rows = new List<(Guid Org, string Cycle)>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            rows.Add((reader.GetGuid(0), reader.GetString(1)));
        }

        return rows;
    }

    /// <summary>Claims the pool's oldest job and moves its lease end by <paramref name="fromNow"/>.</summary>
    internal async Task<(Guid Job, Guid Lease, int Epoch)> ClaimAndMoveEndAsync(
        LeaseAgent agent, TimeSpan fromNow)
    {
        var answer = await ClaimAsync(agent);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.Body.GetRawText());
        var held = answer.Body.GetProperty("job");
        held.ValueKind.ShouldBe(JsonValueKind.Object, answer.Body.GetRawText());
        var job = held.GetProperty("job_id").GetGuid();
        var lease = held.GetProperty("lease_id").GetGuid();
        var epoch = held.GetProperty("epoch").GetInt32();
        await SetLeaseEndAsync(lease, fromNow);
        return (job, lease, epoch);
    }

    /// <summary>Audit rows of one job under its organization.</summary>
    internal Task<long> AuditCountAsync(string action, Guid jobId, Guid? org = null) =>
        _fixture.ScalarAsync<long>(
            Database,
            $"""
             select count(*) from public.audit_log
              where org_id = '{org ?? Org:D}' and action = '{action}' and object_id = '{jobId:D}'
             """);

    /// <summary>The actor of the first audit row of one job under its organization.</summary>
    internal Task<string> AuditActorAsync(string action, Guid jobId, Guid? org = null) =>
        _fixture.ScalarAsync<string>(
            Database,
            $"""
             select actor_type || '|' || actor_id from public.audit_log
              where org_id = '{org ?? Org:D}' and action = '{action}' and object_id = '{jobId:D}'
             """);

    /// <summary>Closes a run by owner SQL with triggers skipped: the sweep only reads the run's state.</summary>
    internal Task SetRunStateAsync(Guid run, string state) =>
        ExecuteAsync(
            "begin; set local session_replication_role = replica; "
            + $"update public.run set state = '{state}' where id = '{run:D}'; commit;");
}
