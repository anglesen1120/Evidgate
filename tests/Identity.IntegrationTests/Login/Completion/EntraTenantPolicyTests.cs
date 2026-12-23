using System.Net;
using System.Text.Json.Nodes;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Identity.Login;
using Evidgate.Testing;
using Identity.IntegrationTests.Invites;
using Identity.IntegrationTests.Login.Entra;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Login.Completion;

/// <summary>
/// The Entra tenant policy at sign-in against the real host, the real completion and the real database: a
/// user is admitted only when every organization they hold an active membership in lists the token's
/// tenant. A refusal is the same 403 <c>no_membership</c> as having no membership at all.
/// </summary>
[Trait("Category", "Docker")]
public sealed class EntraTenantPolicyTests : BindTestBase
{
    private const string Entra = "entra";
    private static readonly Guid Tenant = FakeEntraIdp.TenantId;
    private static readonly Guid OtherTenant = FakeEntraIdp.OtherTenantId;
    private static readonly string Subject = FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId);

    /// <summary>The constructor the harness's assembly fixture flows into.</summary>
    public EntraTenantPolicyTests(DatabaseFixture fixture)
        : base(fixture, DatabaseIsolation.Dedicated)
    {
    }

    /// <summary>Two organizations both listing the tenant admit the member.</summary>
    [Fact]
    public async Task TwoOrgsBothListing_Admits()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var orgA = await SeedOrgWithTenantsAsync([Tenant]);
        var orgB = await SeedOrgWithTenantsAsync([Tenant]);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, orgA, userId);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, orgB, userId);

        using var completed = await host.SignInAsync(client, provider: Entra);

        completed.StatusCode.ShouldBe(HttpStatusCode.Found);
        LoginCompletionTestHost.SessionCookieValue(completed).ShouldNotBeNull();
    }

    /// <summary>
    /// One organization listing the tenant and another not listing it: refused, with the very same public
    /// body a memberless account gets (no organization name, no hint).
    /// </summary>
    [Fact]
    public async Task OneOrgListingAndOneNot_Refused()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var listing = await SeedOrgWithTenantsAsync([Tenant]);
        var notListing = await SeedOrgWithTenantsAsync(null);
        var userId = await CreateUserAsync(host, client);

        using var memberless = await host.SignInAsync(client, provider: Entra);
        memberless.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var memberlessAnswer = await PublicAnswerAsync(memberless);

        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, listing, userId);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, notListing, userId);

        using var refused = await host.SignInAsync(client, provider: Entra);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(refused)).ShouldBe(ApiErrorCode.NoMembership);
        (await PublicAnswerAsync(refused)).ShouldBe(memberlessAnswer);
        LoginCompletionTestHost.SessionCookies(refused).ShouldBeEmpty();
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.session")).ShouldBe(0);
    }

    /// <summary>A pending invite of a non-listing organization never blocks the organization that lists the tenant.</summary>
    [Fact]
    public async Task OneListingPlusPendingInviteOfTheOther_Admits()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var listing = await SeedOrgWithTenantsAsync([Tenant]);
        var notListing = await SeedOrgWithTenantsAsync(null);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, listing, userId);
        var invite = await SeedInviteAsync(notListing, FakeEntraIdp.Email);

        using var completed = await host.SignInAsync(client, provider: Entra);

        completed.StatusCode.ShouldBe(HttpStatusCode.Found);
        (await MembershipStateAsync(notListing, invite.MembershipId)).Status.ShouldBe("pending");
    }

    /// <summary>
    /// Accepting the non-listing organization's invite is refused: the membership stays pending, the sign-in
    /// answers 403 <c>no_membership</c> and nothing is revealed about the organization.
    /// </summary>
    [Fact]
    public async Task AcceptingTheNonListingOrgsInvite_IsRefused()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var notListing = await SeedOrgWithTenantsAsync(null);
        await CreateUserAsync(host, client);
        var invite = await SeedInviteAsync(notListing, FakeEntraIdp.Email);

        using var refused = await host.SignInWithInviteAsync(client, invite.Token, provider: Entra);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(refused)).ShouldBe(ApiErrorCode.NoMembership);
        (await MembershipStateAsync(notListing, invite.MembershipId)).Status.ShouldBe("pending");
    }

    /// <summary>A deactivated (removed) membership in a non-listing organization does not count against the member.</summary>
    [Fact]
    public async Task DeactivatedMembershipInNonListingOrg_DoesNotCount()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var listing = await SeedOrgWithTenantsAsync([Tenant]);
        var notListing = await SeedOrgWithTenantsAsync(null);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, listing, userId);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, notListing, userId, status: "removed");

        using var completed = await host.SignInAsync(client, provider: Entra);

        completed.StatusCode.ShouldBe(HttpStatusCode.Found);
    }

    /// <summary>Removing the tenant from the organization's list ends access at the next sign-in.</summary>
    [Fact]
    public async Task RemovingTheTenant_EndsAccessAtTheNextSignIn()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var org = await SeedOrgWithTenantsAsync([Tenant]);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, org, userId);

        using (var admitted = await host.SignInAsync(client, provider: Entra))
        {
            admitted.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        await SetTenantsAsync(org, OtherTenant);

        using var refused = await host.SignInAsync(client, provider: Entra);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(refused)).ShouldBe(ApiErrorCode.NoMembership);
        LoginCompletionTestHost.SessionCookieValue(refused).ShouldBeNull();
    }

    /// <summary>One organization's list never helps another organization's member.</summary>
    [Fact]
    public async Task OneOrgsList_NeverHelpsAnotherOrgsMember()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        await SeedOrgWithTenantsAsync([Tenant]);
        var otherOrg = await SeedOrgWithTenantsAsync([OtherTenant]);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, otherOrg, userId);

        using var refused = await host.SignInAsync(client, provider: Entra);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(refused)).ShouldBe(ApiErrorCode.NoMembership);
    }

    /// <summary>An empty tenant list admits nobody, whatever the membership.</summary>
    [Fact]
    public async Task EmptyList_AdmitsNobody()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var org = await SeedOrgWithTenantsAsync([]);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, org, userId);

        using var refused = await host.SignInAsync(client, provider: Entra);

        refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await LoginCompletionTestHost.ErrorCodeAsync(refused)).ShouldBe(ApiErrorCode.NoMembership);
    }

    /// <summary>
    /// A member of a listing organization who presents a non-listing organization's invite token still signs
    /// in; the non-listing invite stays pending and never locks the member out.
    /// </summary>
    [Fact]
    public async Task ListingMemberPresentingNonListingInvite_AdmitsAndLeavesInvitePending()
    {
        var idp = new FakeEntraIdp();
        using var host = StartHost(idp);
        using var client = host.CreateLoginClient();
        var listing = await SeedOrgWithTenantsAsync([Tenant]);
        var notListing = await SeedOrgWithTenantsAsync(null);
        var userId = await CreateUserAsync(host, client);
        await LoginCompletionTestHost.SeedMembershipAsync(Fixture, listing, userId);
        var invite = await SeedInviteAsync(notListing, FakeEntraIdp.Email);

        using var completed = await host.SignInWithInviteAsync(client, invite.Token, provider: Entra);

        completed.StatusCode.ShouldBe(HttpStatusCode.Found);
        (await MembershipStateAsync(notListing, invite.MembershipId)).Status.ShouldBe("pending");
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

    /// <summary>The error envelope without the per-request id, which differs between any two answers.</summary>
    internal static async Task<string> PublicAnswerAsync(HttpResponseMessage response) =>
        PublicAnswer(await LoginCompletionTestHost.BodyAsync(response));

    /// <summary>The error envelope without the per-request id, which differs between any two answers.</summary>
    internal static string PublicAnswer(string body)
    {
        var envelope = JsonNode.Parse(body)!;
        envelope["error"]!.AsObject().Remove("request_id").ShouldBeTrue("the envelope carries a request id");

        return envelope.ToJsonString();
    }

    private async Task<Guid> CreateUserAsync(LoginCompletionTestHost host, HttpClient client)
    {
        using var first = await host.SignInAsync(client, provider: Entra);
        first.StatusCode.ShouldBe(HttpStatusCode.Forbidden, "a verified identity with no membership is refused and leaves its user row");
        return await LoginCompletionTestHost.UserIdAsync(Fixture, Entra, Subject);
    }

    private async Task<Guid> SeedOrgWithTenantsAsync(Guid[]? tenants)
    {
        var org = await SeedOrgAsync(autobindVerifiedDomain: false);
        if (tenants is not null)
        {
            await Fixture.SeedAsync(
                "update public.organization set allowed_entra_tenant_ids = @tenants::uuid[] where id = @id",
                [("tenants", tenants), ("id", org)],
                Token);
        }

        return org;
    }

    private Task<int> SetTenantsAsync(Guid org, params Guid[] tenants) => Fixture.SeedAsync(
        "update public.organization set allowed_entra_tenant_ids = @tenants::uuid[] where id = @id",
        [("tenants", tenants), ("id", org)],
        Token);
}
