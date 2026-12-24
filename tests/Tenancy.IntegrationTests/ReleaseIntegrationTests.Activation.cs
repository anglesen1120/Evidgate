// The release activation event and the active-release reader: the outbox row is written with the release itself,
// and the keyset page of active releases never crosses a project or org boundary.
#pragma warning disable CA1861
using System.Net;
using Evidgate.BuildingBlocks.Persistence.Tenancy;
using Evidgate.Modules.Orchestrator.Contracts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;

namespace Tenancy.IntegrationTests;

public sealed partial class ReleaseIntegrationTests
{
    private Task<long> ActivatedOutboxCountAsync(RunCreationTests.World world, Guid releaseId) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' "
            + $"and task_type = '{ReleaseActivatedContract.OutboxTaskType}' and aggregate_id = '{releaseId:D}'");

    private Task<long> OutboxCountAsync(RunCreationTests.World world, Guid releaseId) =>
        _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' and aggregate_id = '{releaseId:D}'");

    [Fact]
    public async Task CreateActive_EnqueuesOneReleaseActivatedRow()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);

        var releaseId = await ReleaseWithAsync(world, "activated", "active", ("web", 'a'));

        (await ActivatedOutboxCountAsync(world, releaseId)).ShouldBe(1);
        (await OutboxCountAsync(world, releaseId)).ShouldBe(1);
        (await _fixture.ScalarAsync<string>(
            world.Database,
            $"select aggregate_type from public.outbox where org_id = '{world.Org:D}' "
            + $"and task_type = '{ReleaseActivatedContract.OutboxTaskType}' and aggregate_id = '{releaseId:D}'"))
            .ShouldBe("release");
        (await _fixture.ScalarAsync<string>(
            world.Database,
            $"select payload ->> 'release_id' from public.outbox where org_id = '{world.Org:D}' "
            + $"and task_type = '{ReleaseActivatedContract.OutboxTaskType}' and aggregate_id = '{releaseId:D}'"))
            .ShouldBe(releaseId.ToString("D"));
    }

    [Fact]
    public async Task CreateDraft_WritesNoOutboxRow()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);

        var releaseId = await ReleaseWithAsync(world, "draft-only", state: null, ("web", 'a'));

        (await OutboxCountAsync(world, releaseId)).ShouldBe(0);
    }

    [Fact]
    public async Task ReplayCreateActive_AddsNoSecondRow()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        var key = NewKey();
        var body = Body("activated-replay", OneComponent(world), "active");

        var first = await CreateAsync(world, body, idempotencyKey: key);
        first.Status.ShouldBe(HttpStatusCode.Created, first.ErrorMessage);
        var releaseId = first.Id("release_id");
        var replay = await CreateAsync(world, body, idempotencyKey: key);
        replay.Status.ShouldBe(HttpStatusCode.Created, replay.ErrorMessage);
        replay.Id("release_id").ShouldBe(releaseId);

        (await ActivatedOutboxCountAsync(world, releaseId)).ShouldBe(1);
        (await OutboxCountAsync(world, releaseId)).ShouldBe(1);
    }

    [Fact]
    public async Task CreateActive_FailedOutboxInsert_RollsBackReleaseAndComponents()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, hosts: _hosts);
        await using var crashing = world.Api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITenantDb>();
            services.AddSingleton<TenantDb>();
            services.AddSingleton<ITenantDb>(provider =>
                new ThrowingTenantDb(provider.GetRequiredService<TenantDb>(), "insert into public.outbox"));
        }));
        using var client = crashing.CreateClient();

        var created = await CreateAsync(world, Body("activated-rollback", OneComponent(world), "active"), client: client);

        created.Status.ShouldBe(HttpStatusCode.InternalServerError, created.ErrorMessage);
        (await ReleaseCountAsync(world)).ShouldBe(0);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.release_component where org_id = '{world.Org:D}'")).ShouldBe(0);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.outbox where org_id = '{world.Org:D}' "
            + $"and task_type = '{ReleaseActivatedContract.OutboxTaskType}'")).ShouldBe(0);
        (await _fixture.ScalarAsync<long>(
            world.Database,
            $"select count(*) from public.audit_log where org_id = '{world.Org:D}' and object_type = 'release'"))
            .ShouldBe(0);
    }

    [Fact]
    public async Task ActiveReleaseReader_PagesByKeyset_ScopedToProjectAndOrg()
    {
        await using var world = await RunCreationTests.StartAsync(_fixture, slug: "alpha", hosts: _hosts);
        await using var foreign = await RunCreationTests.StartAsync(_fixture, slug: "beta", hosts: _hosts);
        var releases = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            releases.Add(await ReleaseWithAsync(world, $"page-active-{i}", "active", ("web", 'a')));
        }

        var draft = await ReleaseWithAsync(world, "page-draft", state: null, ("web", 'a'));
        var otherProject = await CreateProjectAsync(world.Client, world.User, world.Org, Unique.Slug("other"));
        var otherRevision = await SeedRevisionAsync(world, otherProject);
        var created = await CreateAsync(
            world,
            Body("other-project-active", [new Component("web", Digest('b'), otherRevision)], "active"),
            project: otherProject);
        created.Status.ShouldBe(HttpStatusCode.Created, created.ErrorMessage);
        var otherProjectRelease = created.Id("release_id");
        var foreignRelease = await ReleaseWithAsync(foreign, "foreign-active", "active", ("web", 'a'));

        var cancellationToken = TestContext.Current.CancellationToken;
        var page1 = await ActivePageAsync(world, world.Project, null, 2, cancellationToken);
        var page2 = await ActivePageAsync(world, world.Project, page1[^1], 2, cancellationToken);
        var page3 = await ActivePageAsync(world, world.Project, page2[^1], 2, cancellationToken);
        var page4 = await ActivePageAsync(world, world.Project, page3[^1], 2, cancellationToken);

        page1.Count.ShouldBe(2);
        page2.Count.ShouldBe(2);
        page3.Count.ShouldBe(1);
        page4.ShouldBeEmpty();
        Guid[] paged = [.. page1, .. page2, .. page3];
        paged.Distinct().Count().ShouldBe(5);
        string[] ordered = [.. paged.Select(id => id.ToString("D"))];
        ordered.ShouldBe(ordered.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        paged.ShouldNotContain(draft);
        paged.ShouldNotContain(otherProjectRelease);
        paged.ShouldNotContain(foreignRelease);
        releases.ShouldAllBe(release => paged.Contains(release));

        var whole = await ActivePageAsync(world, world.Project, null, 100, cancellationToken);
        whole.ShouldBe(paged);

        // The same project id read under the foreign org sees none of its active releases.
        var crossOrg = await ActivePageAsync(world, world.Project, null, 100, cancellationToken, scopeOrg: foreign.Org);
        crossOrg.ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentOutOfRangeException>(
            () => ActivePageAsync(world, world.Project, null, 0, cancellationToken));
    }

    private static async Task<IReadOnlyList<Guid>> ActivePageAsync(
        RunCreationTests.World world,
        Guid projectId,
        Guid? after,
        int limit,
        CancellationToken cancellationToken,
        Guid? scopeOrg = null)
    {
        await using var scope = await world.Api.Services.GetRequiredService<ITenantScopeFactory>()
            .BeginAsync(scopeOrg ?? world.Org, cancellationToken: cancellationToken);
        await using var services = world.Api.Services.CreateAsyncScope();
        var reader = services.ServiceProvider.GetRequiredService<IReleaseAggregationReader>();

        return await reader.GetActiveReleaseIdsAsync(projectId, after, limit, cancellationToken);
    }
}
