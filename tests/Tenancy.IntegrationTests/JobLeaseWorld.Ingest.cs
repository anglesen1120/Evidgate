using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>One planned execution the ingest cases send events for.</summary>
internal sealed record PlannedExecutionRow(Guid ExecutionId, string ExecutionKey, Guid CaseId, Guid RevisionId, string ShardId);

/// <summary>The job, lease and epoch one claim answered.</summary>
internal sealed record ClaimedLease(Guid JobId, Guid LeaseId, int Epoch);

/// <summary>
/// Ingest-side arrange helpers for the job-lease world: planned executions, producer slots, agent event envelopes
/// and the reconcile attempt a consumer runs after a shard closes.
/// </summary>
internal sealed partial class JobLeaseWorld
{
    /// <summary>The job's shard id, the producer id its agents must send under.</summary>
    internal Task<string> ShardOfAsync(Guid jobId) =>
        _fixture.ScalarAsync<string>(Database, $"select shard_id from public.job where id = '{jobId:D}'");

    /// <summary>One unbound producer slot of the run, for a <c>shard-N</c> id; a job seed may have created it already.</summary>
    internal async Task SeedSlotAsync(Guid runId, string producerId)
    {
        var shardIndex = int.Parse(producerId["shard-".Length..], System.Globalization.CultureInfo.InvariantCulture);
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(Database), Org);
        await scope.ExecuteAsync(
            "insert into public.producer_slot (id, org_id, run_id, shard_index, producer_id) "
            + "values (@id, @org_id, @run_id, @shard_index, @producer_id) on conflict do nothing",
            ("id", Guid.CreateVersion7()), ("org_id", Org), ("run_id", runId), ("shard_index", shardIndex),
            ("producer_id", producerId));
        await scope.CommitAsync();
    }

    /// <summary>
    /// Planned executions of one run: <paramref name="inShard"/> in <paramref name="shardId"/> plus optional rows
    /// the cases put in another shard.
    /// </summary>
    internal async Task<IReadOnlyList<PlannedExecutionRow>> SeedPlanAsync(
        Guid runId, string shardId, int inShard, int other = 0, string otherShard = "shard-99")
    {
        await using var scope = await TenantScope.BeginAsync(_fixture.AppConnectionString(Database), Org);
        var rows = new List<PlannedExecutionRow>(inShard + other);
        var runTag = runId.ToString("N")[..8];
        for (var i = 0; i < inShard + other; i++)
        {
            var caseId = Guid.CreateVersion7();
            var revisionId = Guid.CreateVersion7();
            var hash = $"sha256:{new string('b', 60)}{i:x4}";
            var executionKey = (i + 1).ToString("x64", System.Globalization.CultureInfo.InvariantCulture);
            var shard = i < inShard ? shardId : otherShard;
            await scope.ExecuteAsync(
                "insert into public.test_case (id, org_id, project_id, annotation_id, name, framework, first_seen_commit) "
                + "values (@id, @org_id, @project_id, @annotation_id, @name, 'playwright', 'abcdef0')",
                ("id", caseId), ("org_id", Org), ("project_id", Project),
                ("annotation_id", Guid.CreateVersion7()), ("name", $"case-{runTag}-{i}"));
            await scope.ExecuteAsync(
                "insert into public.test_revision (id, org_id, case_id, revision_hash, commit_sha, file_path, "
                + "framework, content_sha256, assertion_hash) values (@id, @org_id, @case_id, @hash, 'abcdef0', "
                + "@path, 'playwright', @hash, @hash)",
                ("id", revisionId), ("org_id", Org), ("case_id", caseId), ("hash", hash),
                ("path", $"tests/case-{runTag}-{i}.spec.ts"));
            await scope.ExecuteAsync(
                "insert into public.variant (id, org_id, project_id, variant_hash, params) "
                + "values (@id, @org_id, @project_id, @hash, '{}') on conflict do nothing",
                ("id", Guid.CreateVersion7()), ("org_id", Org), ("project_id", Project), ("hash", hash));
            var executionId = Guid.CreateVersion7();
            await scope.ExecuteAsync(
                "insert into public.planned_execution (id, org_id, run_id, execution_key, case_revision_id, "
                + "variant_hash, target_env, shard_id) values (@id, @org_id, @run_id, @execution_key, "
                + "@case_revision_id, @variant_hash, 'staging', @shard_id)",
                ("id", executionId), ("org_id", Org), ("run_id", runId), ("execution_key", executionKey),
                ("case_revision_id", revisionId), ("variant_hash", hash), ("shard_id", shard));
            rows.Add(new PlannedExecutionRow(executionId, executionKey, caseId, revisionId, shard));
        }

        await scope.CommitAsync();
        return rows;
    }

    /// <summary>The error envelope without its per-request id, so two refusals can be compared.</summary>
    internal static string RefusalOf(ApiAnswer answer) =>
        string.Join('|', answer.Body.GetProperty("error").EnumerateObject()
            .Where(member => member.Name != "request_id")
            .Select(member => $"{member.Name}={member.Value.GetRawText()}"));

    /// <summary>One agent event envelope naming <paramref name="jobId"/> and <paramref name="epoch"/>.</summary>
    internal static Dictionary<string, object?> AgentEvent(
        Guid eventId,
        string executionKey,
        long sequence,
        Guid jobId,
        int epoch,
        string producerId,
        long attemptNo = 1,
        string type = "test.finished",
        string? status = "passed")
    {
        var envelope = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["schema_version"] = 1,
            ["event_id"] = eventId,
            ["producer_id"] = producerId,
            ["sequence"] = sequence,
            ["job_id"] = jobId,
            ["epoch"] = epoch,
            ["execution_key"] = executionKey,
            ["attempt_no"] = attemptNo,
            ["type"] = type,
            ["occurred_at"] = IngestQaRequests.OccurredAt,
            ["artifact_ids"] = Array.Empty<Guid>(),
            ["ext"] = new { schema = "playwright/1" },
        };
        if (status is not null)
        {
            envelope["status"] = status;
        }

        return envelope;
    }

    /// <summary>One agent-authenticated <c>POST /v1/runs/{r}/events</c>.</summary>
    internal Task<ApiAnswer> PostAgentEventsAsync(
        LeaseAgent agent, Guid runId, params Dictionary<string, object?>[] events) =>
        Client.SendAsync(
            HttpMethod.Post,
            $"/v1/runs/{runId:D}/events",
            As(agent),
            new { schema_version = 1, events });

    /// <summary>Claims one job and asserts the answer carries a job, returning its lease.</summary>
    internal async Task<ClaimedLease> ClaimLeaseAsync(LeaseAgent agent)
    {
        var answer = await ClaimAsync(agent);
        answer.Status.ShouldBe(HttpStatusCode.OK, answer.ErrorMessage);
        var job = answer.Body.GetProperty("job");
        job.ValueKind.ShouldNotBe(System.Text.Json.JsonValueKind.Null, "positive control: the agent claims a job");

        return new ClaimedLease(
            job.GetProperty("job_id").GetGuid(),
            job.GetProperty("lease_id").GetGuid(),
            job.GetProperty("epoch").GetInt32());
    }

    /// <summary>A CI ingest-token client of the main organization and project.</summary>
    internal async Task<(HttpClient Client, Guid TokenId)> CiClientAsync(string name = "ci-ingest")
    {
        var member = TenancyApiFactory.Resolved(user: Admin, orgHeader: Org);
        var (secret, tokenId) = await IngestBearer.CreateTokenAsync(Client, member, Project, name);
        var exchanged = await IngestBearer.ExchangeAsync(Client, secret);
        exchanged.Status.ShouldBe(HttpStatusCode.OK, exchanged.ErrorMessage);

        return (IngestBearer.WithBearer(Host, exchanged.Text("token")!), tokenId);
    }

    internal Task<T> ScalarAsync<T>(string sql) => _fixture.ScalarAsync<T>(Database, sql);

    /// <summary>Walks the run forward to <c>collecting</c> as the consumer would.</summary>
    internal Task CollectAsync(Guid runId) => RunStateWalk.MoveAsync(_fixture, Database, runId, "collecting");

    /// <summary>Closes a run's producer slot with its declared last sequence and count.</summary>
    internal Task CloseSlotAsync(Guid runId, string producerId, long declaredLastSequence, int declaredCount) =>
        _fixture.ExecuteAsync(
            Database,
            $"update public.producer_slot set closed_at = now(), declared_last_sequence = {declaredLastSequence}, "
            + $"declared_count = {declaredCount}, stopped_by = null "
            + $"where org_id = '{Org:D}' and run_id = '{runId:D}' and producer_id = '{producerId}'");

    /// <summary>One reconcile + freeze attempt as the consumer runs it, committed in one tenant scope.</summary>
    internal async Task<ReconcileOutcome> ReconcileAsync(Guid runId)
    {
        await using var services = Host.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(Org, null, false, Token);
        var outcome = await services.ServiceProvider.GetRequiredService<IRunReconciler>()
            .ReconcileAsync(runId, false, false, Token);
        if (outcome.Disposition is ReconcileDisposition.Compared or ReconcileDisposition.ComparedLate
                or ReconcileDisposition.ComparedReprocess
            && outcome.Comparison is { } comparison)
        {
            await services.ServiceProvider.GetRequiredService<IReconcileFinisher>()
                .FinishAsync(runId, comparison, ReconcileSettlement.DecideCollection, Token);
        }

        await scope.CommitAsync();
        return outcome;
    }

    /// <summary>The latest persisted revision's completeness and missing array as one string.</summary>
    internal Task<string> RevisionSummaryAsync(Guid runId) =>
        _fixture.ScalarAsync<string>(
            Database,
            "select completeness::text || '|' || missing::text from public.evidence_revision "
            + $"where org_id = '{Org:D}' and run_id = '{runId:D}' order by revision_no desc limit 1");
}
