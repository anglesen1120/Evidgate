using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Evaluation;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>The ending suites' helpers: an agent finalize, the stored finish reason and the slot a job's shard owns.</summary>
internal sealed partial class JobLeaseWorld
{
    /// <summary>Sends the holder's finalize for its job's shard with the run's own manifest hash.</summary>
    internal async Task<ApiAnswer> FinalizeHeldAsync(
        LeaseAgent agent, Guid runId, Guid jobId, long lastSequence, int count)
    {
        var shard = await ShardOfAsync(jobId);
        var shardIndex = int.Parse(shard["shard-".Length..], CultureInfo.InvariantCulture);
        var manifestHash = await ManifestHashAsync(runId);
        return await Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/finalize",
            As(agent),
            new
            {
                producer_id = shard,
                shard = shardIndex,
                last_sequence = lastSequence,
                count,
                manifest_hash = manifestHash,
            },
            NewKey());
    }

    /// <summary>Sends one passed <c>test.finished</c> per planned execution, in plan order, as the holder at its epoch.</summary>
    internal async Task EndingEmitPassedAsync(
        LeaseAgent agent,
        Guid runId,
        Guid jobId,
        string shard,
        int epoch,
        IReadOnlyList<PlannedExecutionRow> plan)
    {
        var events = plan
            .Select((row, index) => AgentEvent(
                Guid.CreateVersion7(), row.ExecutionKey, index + 1, jobId, epoch, shard))
            .ToArray();
        var answer = await PostAgentEventsAsync(agent, runId, events);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
    }

    /// <summary>The job's stored finish reason, or an empty string when none was written.</summary>
    internal Task<string> FinishReasonAsync(Guid jobId) =>
        _fixture.ScalarAsync<string>(
            Database, $"select coalesce(finish_reason, '') from public.job where id = '{jobId:D}'");

    /// <summary>Whether the producer slot of the job's own shard has been closed; false when no slot exists.</summary>
    internal Task<bool> SlotClosedByJobAsync(Guid jobId) =>
        _fixture.ScalarAsync<bool>(
            Database,
            $"""
             select coalesce((select ps.closed_at is not null
                                from public.producer_slot ps
                                join public.job j on j.org_id = ps.org_id and j.run_id = ps.run_id
                                                 and j.shard_id = ps.producer_id
                               where j.id = '{jobId:D}'), false)
             """);

    /// <summary>
    /// Pins a policy that requires the run's planned cases and counts them on the seeded manifest: the seeded run plans
    /// zero executions and the suite has other members, so without both no verdict could reach a pass.
    /// </summary>
    internal async Task PinPlannedCasesPolicyAsync(Guid runId)
    {
        var revisionId = Guid.CreateVersion7();
        await using var scope = await TenantScope.BeginAsync(_fixture.OwnerConnectionString(Database));
        (await scope.ExecuteAsync(
            """
            insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, state, created_by)
            select @id, @org_id, @project_id, 1, @hash,
                   jsonb_build_object('required_cases', jsonb_agg(c.name order by c.name)), 'active', @created_by
              from public.planned_execution pe
              join public.test_revision tr on tr.org_id = pe.org_id and tr.id = pe.case_revision_id
              join public.test_case c on c.org_id = tr.org_id and c.id = tr.case_id
             where pe.org_id = @org_id and pe.run_id = @run_id
            """,
            ("id", revisionId),
            ("org_id", Org),
            ("project_id", Project),
            ("hash", "sha256:" + Convert.ToHexStringLower(
                SHA256.HashData(Encoding.UTF8.GetBytes($"policy|{runId:D}")))),
            ("run_id", runId),
            ("created_by", Guid.CreateVersion7()))).ShouldBe(1);
        await scope.CommitAsync();

        // A manifest is append-only, so the count is written with triggers skipped.
        await _fixture.ExecuteAsync(
            Database,
            $"""
             begin;
             set local session_replication_role = replica;
             update public.manifest
                set planned_count = (select count(*) from public.planned_execution where run_id = '{runId:D}')
              where id = (select manifest_id from public.run where id = '{runId:D}');
             update public.run set policy_revision_id = '{revisionId:D}' where id = '{runId:D}';
             commit;
             """);
    }

    /// <summary>Evaluates the latest frozen revision and answers the stored live decision, or empty when none was written.</summary>
    internal async Task<string> EvaluateLatestRevisionAsync(Guid runId)
    {
        var revision = await _fixture.ScalarAsync<string>(
            Database,
            $"""
             select coalesce((select id::text || '|' || revision_no::text
                                from public.evidence_revision
                               where org_id = '{Org:D}' and run_id = '{runId:D}'
                               order by revision_no desc limit 1), '')
             """);
        revision.ShouldNotBeNullOrWhiteSpace("the run has an evidence revision to evaluate");
        var parts = revision.Split('|');
        var revisionId = Guid.Parse(parts[0]);
        var revisionNo = int.Parse(parts[1], CultureInfo.InvariantCulture);

        await using var scope = await Host.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(Org, cancellationToken: Token);
        await using var services = Host.Services.CreateAsyncScope();
        var handler = services.ServiceProvider.GetRequiredService<EvidenceRevisionFrozenTaskHandler>();
        await handler.HandleAsync(
            new EvidenceRevisionFrozenPayload(Org, Project, runId, revisionId, revisionNo),
            scope,
            Token);
        await scope.CommitAsync();

        return await _fixture.ScalarAsync<string>(
            Database,
            $"""
             select coalesce((select decision from public.evaluation
                               where org_id = '{Org:D}' and run_id = '{runId:D}'
                               order by created_at desc, id desc limit 1), '')
             """);
    }

    /// <summary>Waits until at least <paramref name="expected"/> sessions of the database wait on a lock.</summary>
    internal async Task WaitForLockWaitersAsync(int expected)
    {
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            var waiting = await _fixture.ScalarAsync<long>(
                Database,
                $"""
                 select count(*) from pg_stat_activity
                  where datname = '{Database}' and wait_event_type = 'Lock' and state = 'active'
                 """);
            if (waiting >= expected)
            {
                return;
            }

            if (deadline.Elapsed > TimeSpan.FromSeconds(20))
            {
                throw new TimeoutException($"expected {expected} lock waiter(s) in {Database}, saw {waiting}");
            }

            await Task.Delay(25, Token);
        }
    }
}
