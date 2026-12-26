using System.Net;
using Evidgate.BuildingBlocks.Pipeline.Agents;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.Pipeline.Endpoints;
using Evidgate.BuildingBlocks.SharedKernel.Authorization;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>
/// Where the worker token and the job token open a route, what principal they carry there, and that a revoked worker
/// or a suspended organization refuses them on the next call.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedTokenAuthenticationTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Each_hosted_token_opens_only_a_route_marked_for_its_kind()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var workerToken = await world.WorkerTokenAsync(worker);
        var binding = Binding(world);
        var jobToken = Issue(world, worker.Id, binding);

        var claimer = await AuthenticateAsync(world, workerToken, HostedWorkerRouteMetadata.Allowed);
        claimer.Caller.ShouldNotBeNull();
        claimer.Caller.Principal.Kind.ShouldBe(PrincipalKind.HostedWorker);
        claimer.Caller.Principal.CredentialId.ShouldBe(worker.Id.ToString("D"));
        claimer.Caller.Principal.ClaimedPermissions.ShouldBe([Permissions.Job.Claim]);
        claimer.Caller.BoundOrgId.ShouldBeNull();

        var executor = await AuthenticateAsync(world, jobToken, HostedJobRouteMetadata.Allowed);
        executor.Caller.ShouldNotBeNull();
        executor.Caller.Principal.Kind.ShouldBe(PrincipalKind.HostedJob);
        executor.Caller.Principal.HostedJob.ShouldBe(binding);
        executor.Caller.BoundOrgId.ShouldBe(world.Org);
        executor.Caller.Principal.ClaimedPermissions.Order(StringComparer.Ordinal).ShouldBe(
            new[]
            {
                Permissions.Artifact.Write, Permissions.Authoring.Read, Permissions.Event.Write, Permissions.Job.Execute,
            }.Order(StringComparer.Ordinal));

        foreach (var (token, marker) in new (string, object)[]
        {
            (workerToken, HostedJobRouteMetadata.Allowed),
            (workerToken, AgentRouteMetadata.Allowed),
            (jobToken, HostedWorkerRouteMetadata.Allowed),
            (jobToken, AgentRouteMetadata.Allowed),
        })
        {
            var refused = await AuthenticateAsync(world, token, marker);
            refused.Caller.ShouldBeNull(marker.GetType().Name);
            refused.Refusal.ShouldNotBeNull().Status.ShouldBe(StatusCodes.Status403Forbidden);
        }
    }

    [Fact]
    public async Task A_hosted_token_is_refused_by_the_served_routes_that_are_not_its_own()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var workerToken = await world.WorkerTokenAsync(worker);
        var jobToken = Issue(world, worker.Id, Binding(world));
        var members = $"/v1/orgs/{world.Org:D}/service-identities";

        foreach (var (method, path, token) in new[]
        {
            (HttpMethod.Get, members, workerToken),
            (HttpMethod.Get, members, jobToken),
            (HttpMethod.Post, "/v1/agents/jobs/claim", workerToken),
            (HttpMethod.Post, "/v1/agents/jobs/claim", jobToken),
            (HttpMethod.Post, "/v1/hosted-workers/jobs/claim", jobToken),
            (HttpMethod.Post, $"/v1/jobs/{Guid.CreateVersion7()}/heartbeat", workerToken),
        })
        {
            using var response = await AgentTestHarness.SendAsync(
                world.TenantClient, method, path, bearer: token, cancellationToken: Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path}");
        }
    }

    [Fact]
    public async Task A_revoked_worker_is_refused_on_the_very_next_call()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var workerToken = await world.WorkerTokenAsync(worker);
        var jobToken = Issue(world, worker.Id, Binding(world));

        using (var revoked = await world.RevokeAsync(worker.Id))
        {
            revoked.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        foreach (var (token, marker) in new (string, object)[]
        {
            (workerToken, HostedWorkerRouteMetadata.Allowed),
            (jobToken, HostedJobRouteMetadata.Allowed),
        })
        {
            var refused = await AuthenticateAsync(world, token, marker);
            refused.Caller.ShouldBeNull();
            refused.Refusal.ShouldNotBeNull().Status.ShouldBe(StatusCodes.Status401Unauthorized);
        }
    }

    [Fact]
    public async Task A_job_token_of_a_suspended_organization_is_refused()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var jobToken = Issue(world, worker.Id, Binding(world));

        await world.Host.ExecuteOwnerSqlAsync(
            "update public.organization set status = 'suspended' where id = @org", ("org", world.Org));

        var refused = await AuthenticateAsync(world, jobToken, HostedJobRouteMetadata.Allowed);
        refused.Caller.ShouldBeNull();
        refused.Refusal.ShouldNotBeNull().Status.ShouldBe(StatusCodes.Status401Unauthorized);
    }

    private static HostedJobBinding Binding(HostedWorld world) =>
        new(world.Project, Guid.CreateVersion7(), Guid.CreateVersion7(), 1, Guid.CreateVersion7(), new string('a', 64));

    private static string Issue(HostedWorld world, Guid workerId, HostedJobBinding binding) =>
        world.Host.Services.GetRequiredService<IHostedJobTokenIssuer>()
            .Issue(world.Org, workerId, binding, world.Host.Clock.GetUtcNow().AddMinutes(5));

    // Asks the host's registered authenticators as the pipeline does, on a request whose route carries one marker.
    private static async Task<(AuthenticatedCaller? Caller, Evidgate.BuildingBlocks.SharedKernel.Results.Error? Refusal)>
        AuthenticateAsync(HostedWorld world, string token, object marker)
    {
        await using var scope = world.Host.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(marker), "probe"));
        accessor.HttpContext = context;
        var request = new BearerRequest(token);
        try
        {
            var authenticators = scope.ServiceProvider.GetServices<ICallerAuthenticator>().ToArray();
            foreach (var authenticator in authenticators)
            {
                if (await authenticator.AuthenticateAsync(request, Token) is { } caller)
                {
                    return (caller, null);
                }
            }

            foreach (var refusing in authenticators.OfType<ICallerRefusalAuthenticator>())
            {
                if (await refusing.RefuseAsync(request, Token) is { } refusal)
                {
                    return (null, refusal);
                }
            }

            return (null, null);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private sealed class BearerRequest(string token) : ICallerRequest
    {
        public string? Header(string name) =>
            string.Equals(name, "Authorization", StringComparison.OrdinalIgnoreCase) ? "Bearer " + token : null;
    }
}
