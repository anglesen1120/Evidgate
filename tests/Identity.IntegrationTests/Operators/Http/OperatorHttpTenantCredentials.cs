using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Evidgate.Modules.Identity.Login;
using Evidgate.Modules.Identity.Operators;
using Evidgate.Modules.Identity.Sessions.Http;
using Identity.IntegrationTests.Login;
using Identity.IntegrationTests.Sessions.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>A real tenant credential minted on the operator host's own database, pepper and clock.</summary>
internal sealed record TenantSession(
    Guid OrgId,
    Guid ProjectId,
    Guid UserId,
    string SessionCookie,
    XsrfPair Xsrf);

/// <summary>
/// Signs a seeded member in through the real customer routes of an <see cref="OperatorHttpTestHost"/> built
/// with <c>tenantSurface</c>, so the tenant cookie shares the host's pepper, database and clock.
/// </summary>
internal static class OperatorHttpTenantCredentials
{
    /// <summary>The customer origin the host binds as its public base URL.</summary>
    internal const string CustomerOrigin = "https://customer.evidgate.test";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A client that never keeps cookies, follows no redirect and speaks to the customer origin.</summary>
    internal static HttpClient CreateTenantClient(this OperatorHttpTestHost host) =>
        host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(CustomerOrigin, UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

    /// <summary>Seeds an active member of <paramref name="orgId"/> with <paramref name="roleCode"/> and signs it in.</summary>
    internal static async Task<TenantSession> SignInMemberAsync(
        this OperatorHttpTestHost host,
        HttpClient client,
        Guid orgId,
        Guid projectId,
        string roleCode = "tenant_admin")
    {
        var subject = "tenant-subject-" + Guid.CreateVersion7().ToString("N");
        var userId = await IdentityTestData.SeedActiveMemberAsync(
            host.Fixture, orgId, roleCode, cancellationToken: Token);
        var email = $"member-{userId:N}@example.test";

        await host.ExecuteOwnerSqlAsync(
            """
            insert into public.user_identity (id, user_id, provider, subject, email_at_provider)
            values (@id, @user_id, 'google', @subject, @email)
            """,
            ("id", Guid.CreateVersion7()),
            ("user_id", userId),
            ("subject", subject),
            ("email", email));

        host.TenantLogin.Result = LoginProviderResult.Ok(
            new VerifiedIdentity("google", subject, email, EmailVerified: true, DisplayName: "Tenant Member"));

        using var start = await client.GetAsync("/v1/auth/oidc/google/start", Token);
        start.StatusCode.ShouldBe(HttpStatusCode.Found, "the tenant sign-in start must redirect to the provider");
        var pendingCookie = SessionTestHost.CookieValue(start, LoginStateCookie.Name);
        pendingCookie.ShouldNotBeNullOrEmpty();

        var protector = host.Services.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector(LoginStateCookie.ProtectorPurpose);
        var payload = JsonSerializer.Deserialize(
            protector.Unprotect(pendingCookie!),
            LoginStateJsonContext.Default.LoginStatePayload);
        payload.ShouldNotBeNull();

        using var callbackRequest = new HttpRequestMessage(
            HttpMethod.Get,
            "/v1/auth/oidc/google/callback?state=" + Uri.EscapeDataString(payload!.State)
                + "&code=authorization-code");
        callbackRequest.Headers.Add("Cookie", LoginStateCookie.Name + "=" + pendingCookie);
        using var callback = await client.SendAsync(callbackRequest, Token);
        callback.StatusCode.ShouldBe(
            HttpStatusCode.Found,
            "the tenant sign-in callback must complete: " + await callback.Content.ReadAsStringAsync(Token));

        var sessionCookie = SessionTestHost.CookieValue(callback, SessionCookieNames.Session);
        sessionCookie.ShouldNotBeNullOrEmpty();

        return new TenantSession(orgId, projectId, userId, sessionCookie!, XsrfPair.From(callback));
    }

    /// <summary>A tenant request carrying the member's session cookie and, for a mutation, its antiforgery pair.</summary>
    internal static HttpRequestMessage Request(
        HttpMethod method,
        string path,
        TenantSession session,
        string? jsonBody = null,
        bool mutation = false)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("X-Evidgate-Org", session.OrgId.ToString("D"));

        if (!mutation)
        {
            request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + session.SessionCookie);
        }
        else
        {
            request.Headers.Add(
                "Cookie",
                SessionCookieNames.Session + "=" + session.SessionCookie + "; " + session.Xsrf.CookieHeader);
            request.Headers.Add("X-XSRF-TOKEN", session.Xsrf.RequestToken);
            request.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString("D"));
        }

        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, System.Text.Encoding.UTF8, "application/json");
        }

        return request;
    }

    /// <summary>One real tenant credential created through the real customer routes.</summary>
    internal sealed record MintedCredentials(
        string ApiToken,
        string ApiTokenPrefix,
        string IngestSecret,
        string CiToken);

    /// <summary>Mints a project API token, an ingest token and its exchanged <c>ci_producer</c> JWT.</summary>
    internal static async Task<MintedCredentials> MintAsync(
        HttpClient tenantClient,
        TenantSession admin,
        DateTimeOffset expiresAt)
    {
        var apiBody = $$"""
            {"name":"operator-ac3","permissions":["run:read"],"expires_at":"{{expiresAt:O}}"}
            """;
        using var apiRequest = Request(HttpMethod.Post, $"/v1/projects/{admin.ProjectId:D}/api-tokens", admin, apiBody, mutation: true);
        using var apiResponse = await tenantClient.SendAsync(apiRequest, Token);
        apiResponse.StatusCode.ShouldBe(
            HttpStatusCode.OK,
            "the tenant admin must mint a project API token: " + await apiResponse.Content.ReadAsStringAsync(Token));
        using var apiDocument = JsonDocument.Parse(await apiResponse.Content.ReadAsStringAsync(Token));
        var apiToken = apiDocument.RootElement.GetProperty("token").GetString();
        apiToken.ShouldNotBeNullOrEmpty();
        var apiPrefix = apiDocument.RootElement.GetProperty("prefix").GetString();
        apiPrefix.ShouldNotBeNullOrEmpty();

        using var ingestRequest = Request(
            HttpMethod.Post,
            $"/v1/projects/{admin.ProjectId:D}/ingest-tokens",
            admin,
            """{"name":"operator-ac3"}""",
            mutation: true);
        using var ingestResponse = await tenantClient.SendAsync(ingestRequest, Token);
        ingestResponse.StatusCode.ShouldBe(
            HttpStatusCode.Created,
            "the tenant admin must mint an ingest token: " + await ingestResponse.Content.ReadAsStringAsync(Token));
        using var ingestDocument = JsonDocument.Parse(await ingestResponse.Content.ReadAsStringAsync(Token));
        var ingestSecret = ingestDocument.RootElement.GetProperty("secret").GetString();
        ingestSecret.ShouldNotBeNullOrEmpty();

        using var exchange = await tenantClient.PostAsync(
            "/v1/ci/token",
            new StringContent($$"""{"ingest_token":"{{ingestSecret}}"}""", System.Text.Encoding.UTF8, "application/json"),
            Token);
        exchange.StatusCode.ShouldBe(
            HttpStatusCode.OK,
            "the ingest secret must exchange for a ci_producer JWT: " + await exchange.Content.ReadAsStringAsync(Token));
        using var exchangeDocument = JsonDocument.Parse(await exchange.Content.ReadAsStringAsync(Token));
        var ciToken = exchangeDocument.RootElement.GetProperty("token").GetString();
        ciToken.ShouldNotBeNullOrEmpty();

        return new MintedCredentials(apiToken!, apiPrefix!, ingestSecret!, ciToken!);
    }
}
