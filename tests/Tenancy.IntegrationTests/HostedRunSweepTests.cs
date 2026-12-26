using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.Persistence.Audit;
using Evidgate.BuildingBlocks.Persistence.Tasks;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Application.Runs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Policy.Application.Evaluation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

/// <summary>
/// Acceptance row 5's sweep half: the expired-lease sweep ends a queued hosted job past its queue timeout as
/// unschedulable with an audit row and the request shows refused/queue_timeout; past the collection deadline the
/// run closes incomplete and an evaluation is INCONCLUSIVE, never PASS.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedRunSweepTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    private static readonly JsonSerializerOptions SnakeCase = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    [Fact]
    public async Task HostedJobPastQueueTimeout_SweepEndsItUnschedulable_AndRunClosesInconclusiveNeverPass()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var runId = created.Id("run_id");
        var jobId = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}' and run_id = '{runId:D}'");
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            "begin; set local session_replication_role = replica; "
            + $"update public.job set queue_timeout_at = now() - interval '1 second' where id = '{jobId:D}'; commit;");

        await RunSweepAsync(hosted);

        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select state from public.job where id = '{jobId:D}'")).ShouldBe("unschedulable");
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database,
            $"select count(*) from public.audit_log where org_id = '{hosted.Org:D}' "
            + $"and action = 'job.unschedulable' and object_id = '{jobId:D}'")).ShouldBe(1);
        var detail = await HostedRunWorld.GetRunAsync(hosted, runId);
        var request = detail.GetProperty("hosted_request");
        request.GetProperty("state").GetString().ShouldBe("refused");
        request.GetProperty("reason").GetString().ShouldBe("queue_timeout");

        await PinPolicyAndExpireAsync(hosted, runId);
        await ReconcileAsync(hosted, runId);
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select state from public.run where id = '{runId:D}'")).ShouldBe("incomplete");
        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select completeness from public.evidence_revision where org_id = '{hosted.Org:D}' and run_id = '{runId:D}'"))
            .ShouldBe("incomplete");

        var decision = await EvaluateAsync(hosted, runId);
        decision.Completeness.ShouldBe("incomplete");
        decision.Decision.ShouldBe("INCONCLUSIVE");
        decision.Decision.ShouldNotBe("PASS");
    }

    private static async Task RunSweepAsync(HostedRunWorld hosted)
    {
        await using var ciApi = TenancyApiFactory.Ci(
            hosted.Fixture.AppConnectionString(hosted.Database), HostedRunWorld.Admitted());
        var token = TestContext.Current.CancellationToken;
        var cycle = Guid.NewGuid().ToString("N");
        var scan = new ExpiredLeaseSweepScanTaskHandler(
            new SweepRoleSource(hosted.Fixture, hosted.Database),
            ciApi.Services.GetRequiredService<ITaskQueueWriter>(),
            NullLogger<ExpiredLeaseSweepScanTaskHandler>.Instance);
        await scan.HandleAsync(new ExpiredLeaseSweepPayload(cycle), null, token);
        var taskCycle = await hosted.Fixture.ScalarAsync<string>(
            hosted.Database,
            $"select payload->>'cycle' from public.task where task_type = '{ExpiredLeaseSweeps.OrgTaskType}' "
            + $"and org_id = '{hosted.Org:D}' order by created_at desc limit 1");
        var orgSweep = new ExpiredLeaseSweepOrgTaskHandler(
            ciApi.Services.GetRequiredService<ITenantScopeFactory>(),
            ciApi.Services.GetRequiredService<ITenantDb>(),
            ciApi.Services.GetRequiredService<IAuditTrail>(),
            ciApi.Services.GetRequiredService<IOptions<JobLeaseOptions>>(),
            ciApi.Services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ExpiredLeaseSweepOrgTaskHandler>.Instance);
        await orgSweep.HandleAsync(new ExpiredLeaseOrgPayload(taskCycle), hosted.Org, token);
    }

    private static async Task PinPolicyAndExpireAsync(HostedRunWorld hosted, Guid runId)
    {
        var policyId = Guid.CreateVersion7();
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $$"""
             insert into public.policy_revision (id, org_id, project_id, revision_no, hash, body, created_by)
             values ('{{policyId:D}}', '{{hosted.Org:D}}', '{{hosted.Project:D}}', 1,
                     'sha256:{{new string('b', 64)}}', '{}', '{{Guid.CreateVersion7():D}}');
             begin; set local session_replication_role = replica;
             update public.run set policy_revision_id = '{{policyId:D}}', collection_deadline_at = now() - interval '1 minute'
              where id = '{{runId:D}}'; commit;
             """);
    }

    private static async Task ReconcileAsync(HostedRunWorld hosted, Guid runId)
    {
        var token = TestContext.Current.CancellationToken;
        var payload = JsonSerializer.Deserialize<RunReconcilePayload>(
            RunReconcileContract.DeadlinePayloadJson(runId), SnakeCase)!;
        await using var services = hosted.World.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(hosted.Org, null, false, token);
        var handler = new ReconcileRunTaskHandler(
            services.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<ReconcileRunTaskHandler>.Instance);
        await handler.HandleAsync(payload, scope, token);
        await scope.CommitAsync(token);
    }

    private static async Task<EvaluationRecord> EvaluateAsync(HostedRunWorld hosted, Guid runId)
    {
        var token = TestContext.Current.CancellationToken;
        await using var services = hosted.World.Api.Services.CreateAsyncScope();
        await using var scope = await services.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(hosted.Org, null, false, token);
        var handler = services.ServiceProvider.GetRequiredService<EvaluateRunCommandHandler>();
        var result = await handler.Handle(new EvaluateRunCommand(runId, 1, EvaluationMode.Live), token);
        await scope.CommitAsync(token);
        result.IsSuccess.ShouldBeTrue("the evaluation handler raises instead of returning a failure");
        return result.Value;
    }
}
