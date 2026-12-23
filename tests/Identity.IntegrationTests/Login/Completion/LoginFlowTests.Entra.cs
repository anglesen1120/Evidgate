using System.Net;
using System.Text.Json;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.Modules.Identity.Login;
using Evidgate.Testing;
using Identity.IntegrationTests.Login.Entra;
using Microsoft.Extensions.Logging;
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

    /// <summary>A replayed Entra callback is refused as 401 token_invalid and leaves exactly one session.</summary>
    [Fact]
    public async Task EntraReplayedCallback_Answers401AndKeepsOneSession()
    {
        var idp = new FakeEntraIdp(now: DateTimeOffset.UtcNow);
        var subject = FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId);
        using var host = LoginCompletionTestHost.Start(Fixture, idp.LoginProvider);
        using var client = host.CreateLoginClient();

        var orgId = await LoginCompletionTestHost.EstablishMemberAsync(Fixture, host, client, Entra, subject);
        await AllowEntraTenantAsync(orgId, FakeEntraIdp.TenantId);

        using var start = await client.SendAsync(
            LoginCompletionTestHost.StartRequest(Entra),
            LoginCompletionTestHost.Token);
        start.StatusCode.ShouldBe(HttpStatusCode.Found);
        var (payload, cookieValue) = host.PendingLogin(start);

        using var first = await client.SendAsync(
            LoginCompletionTestHost.CallbackRequest(Entra, cookieValue, payload.State),
            LoginCompletionTestHost.Token);
        first.StatusCode.ShouldBe(HttpStatusCode.Found);

        using var replay = await client.SendAsync(
            LoginCompletionTestHost.CallbackRequest(Entra, cookieValue, payload.State),
            LoginCompletionTestHost.Token);

        replay.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await LoginCompletionTestHost.ErrorCodeAsync(replay)).ShouldBe(ApiErrorCode.TokenInvalid);
        LoginCompletionTestHost.SessionCookies(replay).ShouldBeEmpty();
        (await LoginCompletionTestHost.CountAsync(Fixture, "select count(*) from public.session")).ShouldBe(1);
    }

    /// <summary>
    /// Neither the ID token, the tenant id, the object id, the address nor the client secret reaches a log
    /// line or the audit metadata of an Entra sign-in, and the tenant-policy refusal logs only its closed
    /// reason code.
    /// </summary>
    [Fact]
    public async Task EntraSignIn_LogsAndAuditCarryNoTokenTenantObjectAddressOrSecret()
    {
        using var logs = new CapturingLoggerProvider();
        using var loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        var idp = new FakeEntraIdp(now: DateTimeOffset.UtcNow, loggers: loggers);
        var subject = FakeEntraIdp.SubjectOf(FakeEntraIdp.TenantId, FakeEntraIdp.ObjectId);
        using var host = LoginCompletionTestHost.Start(
            Fixture,
            new LoginHostSettings { LogProvider = logs, Providers = [idp.LoginProvider] });
        using var client = host.CreateLoginClient();

        var orgId = await LoginCompletionTestHost.EstablishMemberAsync(Fixture, host, client, Entra, subject);
        await AllowEntraTenantAsync(orgId, FakeEntraIdp.TenantId);

        using (var completed = await host.SignInAsync(client, provider: Entra))
        {
            completed.StatusCode.ShouldBe(HttpStatusCode.Found);
        }

        var auditMetadata = await LoginCompletionTestHost.OwnerScalarAsync<string>(
            Fixture,
            "select metadata::text from public.audit_log where org_id = @org_id and action = 'auth.login'",
            [("org_id", orgId)]);
        using (var document = JsonDocument.Parse(auditMetadata))
        {
            var metadata = document.RootElement;
            metadata.EnumerateObject().Select(property => property.Name).ShouldBe(["provider"]);
            metadata.GetProperty("provider").GetString().ShouldBe(Entra);
        }

        auditMetadata.ShouldNotContain(FakeEntraIdp.TenantId.ToString("D"), Case.Insensitive);
        auditMetadata.ShouldNotContain(FakeEntraIdp.ObjectId.ToString("D"), Case.Insensitive);
        auditMetadata.ShouldNotContain(FakeEntraIdp.Email, Case.Insensitive);

        // A token with the wrong nonce is refused (warning) and produces the non-vacuity for the log scan.
        string? refusedToken = null;
        idp.IdTokenOverride = () => refusedToken = idp.Mint(claims: bag => bag["nonce"] = "another-nonce");
        using (var refused = await host.SignInAsync(client, provider: Entra))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // Removing the tenant from the organization's list refuses the next valid sign-in and logs the reason.
        await Fixture.SeedAsync(
            "update public.organization set allowed_entra_tenant_ids = @tenants::uuid[] where id = @id",
            [("tenants", new[] { FakeEntraIdp.OtherTenantId }), ("id", orgId)],
            LoginCompletionTestHost.Token);
        idp.IdTokenOverride = null;
        const string Refusal = "Entra tenant policy refused sign-in: tenant_not_admitted";
        int Refusals() => logs.Entries.Count(entry => entry.Message.Contains(Refusal, StringComparison.Ordinal));
        var refusalsBefore = Refusals();
        using (var notAdmitted = await host.SignInAsync(client, provider: Entra))
        {
            notAdmitted.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            (await LoginCompletionTestHost.ErrorCodeAsync(notAdmitted)).ShouldBe(ApiErrorCode.NoMembership);
        }

        refusedToken.ShouldNotBeNull();
        Refusals().ShouldBe(refusalsBefore + 1);
        foreach (var text in logs.Entries.SelectMany(entry => entry.Texts))
        {
            text.ShouldNotContain(refusedToken!);
            text.ShouldNotContain(FakeEntraIdp.ClientSecret);
            text.ShouldNotContain(FakeEntraIdp.TenantId.ToString("D"), Case.Insensitive);
            text.ShouldNotContain(FakeEntraIdp.ObjectId.ToString("D"), Case.Insensitive);
            text.ShouldNotContain(FakeEntraIdp.Email, Case.Insensitive);
        }

        foreach (var entry in logs.Entries)
        {
            entry.Exception.ShouldBeNull("attached exceptions can leak provider details");
        }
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
