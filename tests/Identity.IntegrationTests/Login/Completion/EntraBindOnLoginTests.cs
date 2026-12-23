using System.Net;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Identity.Login;
using Evidgate.Testing;
using Identity.IntegrationTests.Invites;
using Identity.IntegrationTests.Login.Entra;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Login.Completion;

/// <summary>
/// Entra invite binding through the real routes, completion and binder: an Entra identity binds a pending
/// invite only when it has a verified address AND the organization lists the token's tenant. Either half
/// missing leaves the membership pending; an unknown identity without a verified address creates no user.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EntraBindOnLoginTests : BindTestBase
{
    private const string Entra = "entra";
    private static readonly Guid Tenant = FakeEntraIdp.TenantId;
    private static readonly string Subject = FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId);

    /// <summary>The constructor the harness's assembly fixture flows into.</summary>
    public EntraBindOnLoginTests(DatabaseFixture fixture)
        : base(fixture, DatabaseIsolation.Dedicated)
    {
    }

    /// <summary>Verified address and listed tenant: the invite binds, the login completes with a session.</summary>
    [Fact]
    public async Task VerifiedAddressAndListedTenant_BindsAndCompletesTheLogin()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var org = await SeedOrgWithTenantsAsync([Tenant]);
        var invite = await SeedInviteAsync(org, FakeEntraIdp.Email);

        using var callback = await host.SignInWithInviteAsync(client, invite.Token, provider: Entra);

        callback.StatusCode.ShouldBe(HttpStatusCode.Found);
        LoginCompletionTestHost.SessionCookieValue(callback).ShouldNotBeNull();
        var userId = await LoginCompletionTestHost.UserIdAsync(Fixture, Entra, Subject);
        var state = await MembershipStateAsync(org, invite.MembershipId);
        state.Status.ShouldBe("active");
        state.UserId.ShouldBe(userId);
    }

    /// <summary>A listed tenant with no verified address binds nothing and creates no user at all.</summary>
    [Fact]
    public async Task ListedTenantWithoutVerifiedAddress_LeavesPendingAndCreatesNoUser()
    {
        var idp = new FakeEntraIdp();
        idp.IdTokenOverride = () => idp.Mint(claims: bag => bag.Remove("xms_edov"));
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var org = await SeedOrgWithTenantsAsync([Tenant]);
        var invite = await SeedInviteAsync(org, FakeEntraIdp.Email);

        using var callback = await host.SignInWithInviteAsync(client, invite.Token, provider: Entra);

        callback.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(callback)).ShouldBe(ApiErrorCode.NoMembership);
        (await MembershipStateAsync(org, invite.MembershipId)).Status.ShouldBe("pending");
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.\"user\"")).ShouldBe(0);
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.user_identity")).ShouldBe(0);
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.session")).ShouldBe(0);
    }

    /// <summary>A verified address whose tenant the organization does not list leaves the invite pending.</summary>
    [Fact]
    public async Task VerifiedAddressButTenantNotListed_LeavesPending()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var org = await SeedOrgAsync(autobindVerifiedDomain: false);
        var invite = await SeedInviteAsync(org, FakeEntraIdp.Email);

        using var callback = await host.SignInWithInviteAsync(client, invite.Token, provider: Entra);

        callback.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(callback)).ShouldBe(ApiErrorCode.NoMembership);
        var state = await MembershipStateAsync(org, invite.MembershipId);
        state.Status.ShouldBe("pending");
        state.UserId.ShouldBeNull();
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.session")).ShouldBe(0);
    }

    /// <summary>A known identity without a verified address binds nothing either: the invite stays pending.</summary>
    [Fact]
    public async Task KnownIdentityWithoutVerifiedAddress_DoesNotBind()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var memberOrg = await SeedOrgWithTenantsAsync([Tenant]);
        var inviteOrg = await SeedOrgWithTenantsAsync([Tenant]);
        using (var first = await host.SignInAsync(client, provider: Entra))
        {
            first.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        var userId = await LoginCompletionTestHost.UserIdAsync(Fixture, Entra, Subject);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, memberOrg, userId);
        var invite = await SeedInviteAsync(inviteOrg, FakeEntraIdp.Email);

        idp.IdTokenOverride = () => idp.Mint(claims: bag => bag.Remove("xms_edov"));

        using var callback = await host.SignInWithInviteAsync(client, invite.Token, provider: Entra);

        callback.StatusCode.ShouldBe(HttpStatusCode.Found);
        var state = await MembershipStateAsync(inviteOrg, invite.MembershipId);
        state.Status.ShouldBe("pending");
        state.UserId.ShouldBeNull();
    }

    private LoginCompletionTestHost StartHost(FakeEntraIdp idp) =>
        LoginCompletionTestHost.Start(
            Fixture,
            new LoginHostSettings
            {
                InvitePepper = Pepper,
                InvitePepperVersion = PepperVersion,
                Providers = [idp.LoginProvider],
            });

    private async Task<Guid> SeedOrgWithTenantsAsync(Guid[] tenants)
    {
        var org = await SeedOrgAsync(autobindVerifiedDomain: false);
        await Fixture.SeedAsync(
            "update public.organization set allowed_entra_tenant_ids = @tenants::uuid[] where id = @id",
            [("tenants", tenants), ("id", org)],
            Token);
        return org;
    }
}
