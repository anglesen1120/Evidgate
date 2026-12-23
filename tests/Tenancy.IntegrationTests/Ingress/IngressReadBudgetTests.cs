using System.Net;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>Ingress read budgets through the real tenant resolution: org reads spend the resolved org's partition,
/// another org cannot be named into it, and a tenantless read spends its caller's partition.</summary>
[Trait("Category", "Docker")]
public sealed class IngressReadBudgetTests(PostgresTenancyFixture fixture)
{
    [Fact]
    public async Task OrgRead_OverBudget_Is429RateLimited_AndAnotherOrgAtTheSameAddressIsServed()
    {
        await using var scene = await IngressAbuseScene.StartAsync(fixture, new IngressBudgets(OrgRead: 3));
        var orgA = await scene.CreateOrgAsync();
        var orgB = await scene.CreateOrgAsync();

        for (var i = 0; i < 3; i++)
        {
            (await scene.ListProjectsAsync(orgA.Id, orgA.Owner)).Status.ShouldBe(HttpStatusCode.OK);
        }

        var refused = await scene.ListProjectsAsync(orgA.Id, orgA.Owner);
        scene.ShouldBeRateLimited(refused, scene.Forbidden(orgA.Id, orgA.Owner, orgB.Id, orgB.Owner));

        // Same client address, same moment: the second org still has its own full read budget.
        for (var i = 0; i < 3; i++)
        {
            (await scene.ListProjectsAsync(orgB.Id, orgB.Owner)).Status.ShouldBe(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task CrossOrgNaming_IsRefused_AndSpendsNothingOfTheNamedOrgsReadBudget()
    {
        await using var scene = await IngressAbuseScene.StartAsync(fixture, new IngressBudgets(OrgRead: 3));
        var orgA = await scene.CreateOrgAsync();
        var orgB = await scene.CreateOrgAsync();
        var memberA = await scene.AddMemberAsync(orgA);
        var tokenA = await scene.BearerAsync(orgA, 0);

        // A member of A names B in the route and in the org header: both refused before any tenant opens.
        (await scene.ListProjectsAsync(orgB.Id, memberA)).Status.ShouldBe(HttpStatusCode.Forbidden);
        var byHeader = await scene.Anonymous.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{orgB.Projects[0]}",
            IngressAbuseScene.Member(memberA, orgHeader: orgB.Id));
        byHeader.Status.ShouldBe(HttpStatusCode.Forbidden);

        // Each refusal cost the member's own read budget: the third spends the last permit, the fourth is over it.
        (await scene.ListProjectsAsync(orgB.Id, memberA)).Status.ShouldBe(HttpStatusCode.Forbidden);
        scene.ShouldBeRateLimited(await scene.ListProjectsAsync(orgB.Id, memberA), scene.Forbidden(orgB.Id));

        // A service token of A naming B in the route is refused; its org header is ignored and leaves it bound to A.
        var byTokenRoute = await tokenA.SendAsync(HttpMethod.Get, $"/v1/orgs/{orgB.Id}/projects", _ => { });
        byTokenRoute.Status.ShouldBe(HttpStatusCode.NotFound);
        var byTokenHeader = await tokenA.SendAsync(
            HttpMethod.Get,
            $"/v1/projects/{orgB.Projects[0]}",
            headers => headers.Add("X-Evidgate-Org", orgB.Id.ToString()));
        (byTokenHeader.Status is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            .ShouldBeTrue($"expected a cross-org refusal, got {(int)byTokenHeader.Status}");

        // None of the refused calls could spend B's budget: B still gets all three of its reads, then 429.
        for (var i = 0; i < 3; i++)
        {
            (await scene.ListProjectsAsync(orgB.Id, orgB.Owner)).Status.ShouldBe(HttpStatusCode.OK);
        }

        scene.ShouldBeRateLimited(await scene.ListProjectsAsync(orgB.Id, orgB.Owner), scene.Forbidden(orgB.Id));
    }

    [Fact]
    public async Task TenantlessRead_IsBoundedByItsOwnCallerPartition_AndDoesNotSpendAnOrgsReadBudget()
    {
        await using var scene = await IngressAbuseScene.StartAsync(fixture, new IngressBudgets(OrgRead: 4));
        var orgA = await scene.CreateOrgAsync();
        var orgB = await scene.CreateOrgAsync();

        for (var i = 0; i < 4; i++)
        {
            (await scene.Anonymous.SendAsync(HttpMethod.Get, "/v1/orgs", IngressAbuseScene.Member(orgA.Owner)))
                .Status.ShouldBe(HttpStatusCode.OK);
        }

        var refused = await scene.Anonymous.SendAsync(HttpMethod.Get, "/v1/orgs", IngressAbuseScene.Member(orgA.Owner));
        scene.ShouldBeRateLimited(refused, scene.Forbidden(orgA.Id, orgA.Owner, orgB.Id, orgB.Owner));

        // The partition is the caller's: another caller at the same address is still served.
        (await scene.Anonymous.SendAsync(HttpMethod.Get, "/v1/orgs", IngressAbuseScene.Member(orgB.Owner)))
            .Status.ShouldBe(HttpStatusCode.OK);

        // The tenantless reads spent no organization budget: A still gets its full org-scoped read budget.
        for (var i = 0; i < 4; i++)
        {
            (await scene.ListProjectsAsync(orgA.Id, orgA.Owner)).Status.ShouldBe(HttpStatusCode.OK);
        }

        scene.ShouldBeRateLimited(await scene.ListProjectsAsync(orgA.Id, orgA.Owner), scene.Forbidden(orgA.Id));
    }
}
