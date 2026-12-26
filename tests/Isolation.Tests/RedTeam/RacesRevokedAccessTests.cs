using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Isolation.Tests.Api;
using Shouldly;
using Xunit;

namespace Isolation.Tests.RedTeam;

/// <summary>
/// One credential, two requests, and the access behind it removed in between: the second is refused. Removal of a
/// support grant between two operator requests is covered by the Identity suite
/// (<c>OperatorHttpSupportAccessTests.GrantRevokedOrExpiredBetweenRequests_RefusesTheSecondWithoutNewAudit</c>).
/// </summary>
[Collection(RedTeamBackgroundSuite.Name)]
public sealed class RacesRevokedAccessTests(RedTeamBackgroundFixture red) : RedTeamTest(red)
{
    private static readonly string[] ReadRuns = ["run:read"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string RunsUrl => $"/v1/projects/{Red.HomeProject.Id:D}/runs";

    private string TokensUrl => $"/v1/projects/{Red.HomeProject.Id:D}/api-tokens";

    private string MembershipUrl(IsolationUser member) =>
        $"/v1/orgs/{Red.Attacker.Id:D}/memberships/{member.MembershipId:D}";

    [Fact]
    [Attack(AttackClass.RevokedAccess)]
    [Trait("Category", "Docker")]
    public async Task RemovedMember_IsRefusedOnTheNextAndOnParallelRequests()
    {
        var member = await SeedMemberAsync("tenant_admin");
        using var client = Red.Factory.MemberClient(member, Red.Attacker.Id);
        await AssertReadsRunsAsync(client);

        await DeleteAsync(MembershipUrl(member));

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.GetAsync(RunsUrl, Token)));
        foreach (var answer in answers)
        {
            using (answer)
            {
                answer.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
                (await answer.Content.ReadAsStringAsync(Token))
                    .ShouldNotContain(Red.HomeProject.RunIds[0].ToString("D"));
            }
        }
    }

    [Fact]
    [Attack(AttackClass.RevokedAccess)]
    [Trait("Category", "Docker")]
    public async Task RevokedRole_IsNotHonouredByTheNextWrite()
    {
        var member = await SeedMemberAsync("tenant_admin", "viewer");
        using var client = Red.Factory.MemberClient(member, Red.Attacker.Id);
        using (var first = await CreateTokenAsync(client))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        await DeleteAsync($"{MembershipUrl(member)}/roles/{Red.World.BuiltInRoleIds["tenant_admin"]:D}");

        using var second = await CreateTokenAsync(client);
        second.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        await AssertReadsRunsAsync(client);
    }

    [Fact]
    [Attack(AttackClass.RevokedAccess)]
    [Trait("Category", "Docker")]
    public async Task ApiTokenOfARemovedMember_StopsAuthenticating()
    {
        var member = await SeedMemberAsync("tenant_admin");
        using var admin = Red.Factory.MemberClient(member, Red.Attacker.Id);
        using var created = await CreateTokenAsync(admin);
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        var secret = (await created.Content.ReadFromJsonAsync<JsonElement>(Token)).GetProperty("token").GetString()!;
        using var service = Red.Factory.ServiceClient(secret);
        await AssertReadsRunsAsync(service);

        await DeleteAsync(MembershipUrl(member));

        using var second = await service.GetAsync(RunsUrl, Token);
        second.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task AssertReadsRunsAsync(HttpClient client)
    {
        using var response = await client.GetAsync(RunsUrl, Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(Token)).ShouldContain(Red.HomeProject.RunIds[0].ToString("D"));
    }

    private async Task<HttpResponseMessage> CreateTokenAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokensUrl)
        {
            Content = JsonContent.Create(new
            {
                name = "red-team-" + Guid.NewGuid().ToString("N")[..12],
                permissions = ReadRuns,
                expires_at = DateTimeOffset.UtcNow.AddDays(1),
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        return await client.SendAsync(request, Token);
    }

    /// <summary>The removal through the product's own route, so whatever it invalidates is invalidated.</summary>
    private async Task DeleteAsync(string url)
    {
        using var client = Red.AttackerClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, url);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
        using var response = await client.SendAsync(request, Token);
        response.IsSuccessStatusCode.ShouldBeTrue(
            $"DELETE {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Token)}");
    }

    /// <summary>A member of the attacker's org that only one test uses, so removing it disturbs no other.</summary>
    private async Task<IsolationUser> SeedMemberAsync(params string[] roles)
    {
        var user = Guid.CreateVersion7();
        var membership = Guid.CreateVersion7();
        var email = $"red-team-{user:N}@example.test";
        await using var db = await Red.OpenSuperuserAsync();
        await RedTeamFixture.ExecuteAsync(
            db,
            """
            insert into public."user" (id, email) values (@user, @email);
            insert into public.membership (id, org_id, user_id, invited_email, status)
            values (@membership, @org, @user, @email, 'active');
            """,
            Token,
            ("user", user),
            ("membership", membership),
            ("org", Red.Attacker.Id),
            ("email", email));
        foreach (var role in roles)
        {
            await RedTeamFixture.ExecuteAsync(
                db,
                "insert into public.membership_role (id, org_id, membership_id, role_id) values (@id, @org, @membership, @role)",
                Token,
                ("id", Guid.CreateVersion7()),
                ("org", Red.Attacker.Id),
                ("membership", membership),
                ("role", Red.World.BuiltInRoleIds[role]));
        }

        return new IsolationUser("red-team member", user, email, membership, roles);
    }
}
