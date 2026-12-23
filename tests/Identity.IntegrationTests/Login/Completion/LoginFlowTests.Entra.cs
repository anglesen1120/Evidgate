using System.Net;
using Evidgate.Modules.Identity.Login;
using Identity.IntegrationTests.Login.Entra;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Login.Completion;

/// <summary>
/// The Entra half of the whole callback against the real host and a real database: the real
/// <c>EntraLoginProvider</c> and validator over <see cref="FakeEntraIdp"/> (no Microsoft call), the identity
/// <c>{tid}:{oid}</c>, the session row and cookie, and the organization allow-list hook.
/// </summary>
public sealed partial class LoginFlowTests
{
    private const string Entra = "entra";

    [Fact]
    public async Task EntraHappyPath_EndsWithASessionRowACookieAndA302()
    {
        var idp = new FakeEntraIdp(now: DateTimeOffset.UtcNow);
        var subject = FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId);
        using var host = LoginCompletionTestHost.Start(Fixture, idp.LoginProvider);
        using var client = host.CreateLoginClient();

        var orgId = await LoginCompletionTestHost.EstablishMemberAsync(Fixture, host, client, Entra, subject);
        await AllowEntraTenantAsync(orgId, FakeEntraIdp.TenantId);

        using var completed = await host.SignInAsync(client, provider: Entra, returnUrl: "/runs/42");

        completed.StatusCode.ShouldBe(HttpStatusCode.Found);
        completed.Headers.Location!.OriginalString.ShouldBe("/runs/42");
        LoginCompletionTestHost.SessionCookieValue(completed).ShouldNotBeNullOrEmpty();

        var userId = await LoginCompletionTestHost.UserIdAsync(Fixture, Entra, subject);
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.\"user\"")).ShouldBe(1);
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.user_identity")).ShouldBe(1);
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.session")).ShouldBe(1);
        (await LoginCompletionTestHost.OwnerScalarAsync<Guid>(
            Fixture,
            "select user_id from public.user_identity where provider = 'entra' and subject = @subject",
            [("subject", subject)]))
            .ShouldBe(userId);
    }

    [Fact]
    public async Task EntraWithoutVerifiedAddress_SignsIn_WithNoAddressOnTheIdentity()
    {
        var idp = new FakeEntraIdp(now: DateTimeOffset.UtcNow);
        var subject = FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId);
        using var host = LoginCompletionTestHost.Start(Fixture, idp.LoginProvider);
        using var client = host.CreateLoginClient();

        var orgId = await LoginCompletionTestHost.EstablishMemberAsync(Fixture, host, client, Entra, subject);
        await AllowEntraTenantAsync(orgId, FakeEntraIdp.TenantId);

        // The account exists; a later token without xms_edov carries no address and still signs in.
        idp.IdTokenOverride = () => idp.Mint(claims: bag => bag.Remove("xms_edov"));

        using var completed = await host.SignInAsync(client, provider: Entra);

        completed.StatusCode.ShouldBe(HttpStatusCode.Found);
        var userId = await LoginCompletionTestHost.UserIdAsync(Fixture, Entra, subject);
        (await LoginCompletionTestHost.OwnerScalarAsync<string?>(
            Fixture,
            "select email_at_provider from public.user_identity where user_id = @user_id",
            [("user_id", userId)]))
            .ShouldBeNull("without xms_edov true the provider verified no address");
    }

    /// <summary>
    /// The organization allow-list hook: writes the Entra tenant ids a member of <paramref name="orgId"/> may
    /// sign in from. The column is <c>organization.allowed_entra_tenant_ids</c> (uuid[]).
    /// </summary>
    private async Task AllowEntraTenantAsync(Guid orgId, params Guid[] tenantIds)
    {
        var updated = await Fixture.SeedAsync(
            "update public.organization set allowed_entra_tenant_ids = @tenants::uuid[] where id = @id",
            [("tenants", tenantIds), ("id", orgId)],
            LoginCompletionTestHost.Token);
        updated.ShouldBe(1);
    }
}
