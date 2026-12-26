using System.Net;
using System.Text;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.Pipeline.Tenancy;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Modules.Authoring.Application.GeneratedScripts;
using Evidgate.Modules.Orchestrator.Application.Hosted;
using Evidgate.Modules.Orchestrator.Application.Jobs;
using Evidgate.Modules.Orchestrator.Contracts;
using Evidgate.Modules.Orchestrator.Infrastructure.Persistence;
using Mediator;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The hosted worker's claim on PostgreSQL: one lease per claim key, the job token's reach while the lease lives,
/// and a queued job that may no longer run.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedClaimTests(PostgresTenancyFixture fixture, TenancyHostPool hosts)
    : IClassFixture<TenancyHostPool>
{
    [Fact]
    public async Task Claim_LeasesOnce_ReplaysTheKey_AndTheJobTokenEndsWithTheLease()
    {
        await using var hosted = await QueuedAsync();
        var worker = await AddWorkerAsync(hosted);
        var jobId = await JobIdAsync(hosted);

        var first = (await ClaimAsync(hosted, worker, jobId, "key-1")).ShouldNotBeNull();
        var again = (await ClaimAsync(hosted, worker, jobId, "key-1")).ShouldNotBeNull();
        var other = await ClaimAsync(hosted, worker, jobId, "key-2");

        first.Epoch.ShouldBe(1);
        first.ProjectId.ShouldBe(hosted.Project);
        first.ScriptId.ShouldBe(hosted.Script.Script);
        again.LeaseId.ShouldBe(first.LeaseId);
        again.JobToken.ShouldNotBeEmpty();
        other.ShouldBeNull();
        var candidates = await hosted.World.Api.Services.GetRequiredService<HostedClaimCandidates>()
            .ReadAsync(worker, "key-1", TestContext.Current.CancellationToken);
        candidates[0].ShouldBe(new HostedCandidate(hosted.Org, jobId));

        var runId = await hosted.Fixture.ScalarAsync<Guid>(
            hosted.Database, $"select run_id from public.job where id = '{jobId:D}'");
        var token = RequestPrincipal.ForHostedJob(
            worker,
            new HostedJobBinding(hosted.Project, runId, jobId, first.Epoch, hosted.Script.Script, hosted.Script.Hash),
            [Permissions.Job.Execute, Permissions.Authoring.Read]);
        var beat = Encoding.UTF8.GetBytes($$"""{"lease_id":"{{first.LeaseId}}","epoch":{{first.Epoch}}}""");
        var revision = new GetApprovedScriptRevisionQuery(hosted.Project, hosted.Script.Script);
        (await AsAsync(hosted, token, mediator => mediator.Send(new HeartbeatJobCommand(jobId, beat))))
            .IsSuccess.ShouldBeTrue();
        (await AsAsync(hosted, token, mediator => mediator.Send(revision))).Value.ContentHash
            .ShouldBe(hosted.Script.Hash);

        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"update public.job_lease set expires_at = now() - interval '1 second' where id = '{first.LeaseId:D}'");

        (await AsAsync(hosted, token, mediator => mediator.Send(new HeartbeatJobCommand(jobId, beat))))
            .Error.ShouldBe(AgentJobErrors.StaleLease);
        (await AsAsync(hosted, token, mediator => mediator.Send(revision))).Error.ShouldBe(AgentJobErrors.StaleLease);
    }

    [Fact]
    public async Task Claim_AfterTheOriginWasRemoved_EndsTheJobUnschedulable()
    {
        await using var hosted = await QueuedAsync();
        var worker = await AddWorkerAsync(hosted);
        var jobId = await JobIdAsync(hosted);
        (await HostedRunWorld.RemoveOriginAsync(hosted, hosted.OriginId)).Status.ShouldBe(HttpStatusCode.NoContent);

        (await ClaimAsync(hosted, worker, jobId, "key-1")).ShouldBeNull();

        (await hosted.Fixture.ScalarAsync<string>(
            hosted.Database, $"select state from public.job where id = '{jobId:D}'")).ShouldBe("unschedulable");
        (await hosted.Fixture.ScalarAsync<long>(
            hosted.Database, $"select count(*) from public.job_lease where job_id = '{jobId:D}'")).ShouldBe(0);
    }

    [Fact]
    public async Task HostedTokens_OpenExactlyTheseRoutes()
    {
        await using var hosted = await HostedRunWorld.StartAsync(fixture, hosts);
        var endpoints = hosted.World.Api.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        Routes<HostedWorkerRouteMetadata>(endpoints).ShouldBe(["POST /v1/hosted-workers/jobs/claim"]);
        Routes<HostedJobRouteMetadata>(endpoints).ShouldBe(
        [
            "GET /v1/projects/{p}/generated-scripts/{s}/revision",
            "POST /v1/artifacts/upload-url",
            "POST /v1/artifacts/{a:guid}/complete",
            "POST /v1/jobs/{j}/heartbeat",
            "POST /v1/runs/{r}/events",
            "POST /v1/runs/{r}/finalize",
        ]);
    }

    private static List<string> Routes<T>(IEnumerable<RouteEndpoint> endpoints)
        where T : class =>
        endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<T>() is not null)
            .SelectMany(endpoint => endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods
                .Select(method => $"{method} {endpoint.RoutePattern.RawText}"))
            .Order(StringComparer.Ordinal)
            .ToList();

    private async Task<HostedRunWorld> QueuedAsync()
    {
        var hosted = await HostedRunWorld.StartAsync(fixture, hosts, HostedChain.Configuration());
        var created = await hosted.CreateAsync();
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        return hosted;
    }

    private static Task<Guid> JobIdAsync(HostedRunWorld hosted) =>
        hosted.Fixture.ScalarAsync<Guid>(hosted.Database, $"select id from public.job where org_id = '{hosted.Org:D}'");

    private static async Task<Guid> AddWorkerAsync(HostedRunWorld hosted)
    {
        var worker = Guid.CreateVersion7();
        var operatorId = Guid.CreateVersion7();
        await hosted.Fixture.ExecuteAsync(
            hosted.Database,
            $"""
             insert into public.platform_operator (id, issuer, subject)
             values ('{operatorId:D}', 'https://idp.example.test', '{operatorId:D}');
             insert into public.hosted_worker (id, name, public_key, expires_at, created_by)
             values ('{worker:D}', 'claim-test', decode(repeat('00', 91), 'hex'), now() + interval '1 day',
                     '{operatorId:D}')
             """);
        return worker;
    }

    private static async Task<HostedClaimedJobDto?> ClaimAsync(HostedRunWorld hosted, Guid worker, Guid jobId, string key)
    {
        var principal = RequestPrincipal.HostedWorker(worker, [Permissions.Job.Claim]);
        var answer = await AsAsync(
            hosted, principal, mediator => mediator.Send(new ClaimHostedJobCommand(jobId, key)), project: false);
        answer.IsSuccess.ShouldBeTrue(answer.Error?.Message);
        return answer.Value.Job;
    }

    private static async Task<T> AsAsync<T>(
        HostedRunWorld hosted,
        IRequestPrincipal principal,
        Func<IMediator, ValueTask<T>> send,
        bool project = true)
    {
        await using var scope = hosted.World.Api.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        using var tenant = provider.GetRequiredService<IRequestTenantContextSetter>()
            .Publish(hosted.Org, project ? hosted.Project : null);
        using var caller = provider.GetRequiredService<IRequestPrincipalSetter>().Publish(principal);
        return await send(provider.GetRequiredService<IMediator>());
    }
}
