using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Evidgate.Modules.Identity.Contracts;
using Evidgate.Modules.Identity.Sessions.Http;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Hosts.IntegrationTests.SecretCanary;

internal sealed partial class CanaryWorld
{
    private const string SessionCookie = "__Host-evidgate_session";
    private const string OperatorCookie = "__Host-evidgate_operator";
    private const string GoogleIssuer = "https://accounts.google.com";
    private const string AntiforgeryCookie = "__Host-evidgate_af";
    private const string XsrfCookie = "XSRF-TOKEN";

    private CanaryActor? _admin;
    private CanaryActor? _staff;

    /// <summary>The org and project the shared admin acts in (created with <see cref="TenantAdminAsync"/>).</summary>
    internal Guid OrgId => _admin?.OrgId ?? throw new InvalidOperationException("call TenantAdminAsync first");

    internal Guid ProjectId => _admin?.ProjectId ?? throw new InvalidOperationException("call TenantAdminAsync first");

    /// <summary>
    /// An org with one project and a <c>tenant_admin</c> member holding a real session made by the real
    /// session store and cookie writer. Created once; later calls return the same actor.
    /// </summary>
    internal async Task<CanaryActor> TenantAdminAsync() => _admin ??= await NewMemberAsync(roleCode: "tenant_admin");

    /// <summary>
    /// Another member (or another org's admin): a user, membership and role grant, then a session. Pass an
    /// existing org to add a member to it, otherwise a new org and project are created.
    /// </summary>
    internal async Task<CanaryActor> NewMemberAsync(string roleCode, Guid? orgId = null, Guid? projectId = null)
    {
        var org = orgId ?? Guid.CreateVersion7();
        var project = projectId ?? Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        if (orgId is null)
        {
            var slug = "canary-" + org.ToString("N")[^8..];
            await ExecuteAsync(
                "insert into public.organization (id, name, slug) values (@id, @name, @slug)",
                ("id", org), ("name", "canary org"), ("slug", slug));
            await ExecuteAsync(
                "insert into public.project (id, org_id, name, slug, case_prefix) values (@id, @org, @name, @slug, @prefix)",
                ("id", project), ("org", org), ("name", "canary project"), ("slug", slug), ("prefix", "C" + project.ToString("N")[^4..].ToUpperInvariant()));
        }

        var membership = Guid.CreateVersion7();
        var email = $"member-{user:N}@example.test";
        await ExecuteAsync("insert into public.\"user\" (id, email) values (@id, @email)", ("id", user), ("email", email));
        await ExecuteAsync(
            "insert into public.membership (id, org_id, user_id, invited_email, status, created_at, updated_at, version) "
            + "values (@id, @org, @user, @email, 'active', now(), now(), 1)",
            ("id", membership), ("org", org), ("user", user), ("email", email));
        await ExecuteAsync(
            "insert into public.membership_role (id, org_id, membership_id, role_id, granted_at, created_at, updated_at, version) "
            + "select @id, @org, @membership, r.id, now(), now(), now(), 1 from public.role r where r.org_id is null and r.code = @code",
            ("id", Guid.CreateVersion7()), ("org", org), ("membership", membership), ("code", roleCode));

        return await OpenSessionAsync(user, org, project);
    }

    /// <summary>A platform operator (listed and enabled) holding a live, recent sign-in and its XSRF pair.</summary>
    internal async Task<CanaryActor> OperatorAsync() => _staff ??= await OpenOperatorSessionAsync();

    private async Task<CanaryActor> OpenSessionAsync(Guid user, Guid org, Guid project)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var created = await scope.ServiceProvider.GetRequiredService<ISessions>()
            .CreateAsync(new SessionCreation(user, "203.0.113.7", "canary-tests/1.0"), Token);
        var ticket = created.IsSuccess
            ? created.Value
            : throw new InvalidOperationException("the session store refused to create a session: " + created.Error?.Code);

        var http = NewHttpContext(scope.ServiceProvider, CanaryEnvironment.CustomerOrigin);
        SessionCookieWriter.Write(
            http,
            ticket,
            ticket.AbsoluteExpiresAt == default ? ticket.ExpiresAt : ticket.AbsoluteExpiresAt,
            scope.ServiceProvider.GetRequiredService<IAntiforgery>(),
            scope.ServiceProvider.GetRequiredService<TimeProvider>());
        var cookies = ReadSetCookies(http);

        return new CanaryActor(
            Tenant, user, org, project, SessionCookie, ticket.CookieValue, PairCookies(cookies),
            Uri.UnescapeDataString(cookies[XsrfCookie]), CanaryEnvironment.CustomerOrigin);
    }

    private async Task<CanaryActor> OpenOperatorSessionAsync()
    {
        var subject = "canary-operator-" + Guid.CreateVersion7().ToString("N");
        await ExecuteAsync(
            "insert into public.platform_operator (issuer, subject, state) values (@issuer, @subject, 'enabled')",
            ("issuer", GoogleIssuer), ("subject", subject));

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var hash = HMACSHA256.HashData(Environment.SessionPepper, Encoding.ASCII.GetBytes("operator-session:" + token));
        var rows = await QueryAsync(
            "select outcome, operator_id, session_id, absolute_expires_at "
            + "from evidgate.operator_session_open(@issuer, @subject, @hash, array[]::bytea[])",
            ("issuer", GoogleIssuer), ("subject", subject), ("hash", hash));
        if (rows[0][0] as string != "opened")
        {
            throw new InvalidOperationException("the operator session did not open: " + rows[0][0]);
        }

        var operatorId = (Guid)rows[0][1]!;
        var sessionId = (Guid)rows[0][2]!;
        var lifetime = new DateTimeOffset(DateTime.SpecifyKind((DateTime)rows[0][3]!, DateTimeKind.Utc)) - DateTimeOffset.UtcNow;

        await using var scope = Host.Services.CreateAsyncScope();
        var http = NewHttpContext(scope.ServiceProvider, CanaryEnvironment.OperatorOrigin);
        http.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, operatorId.ToString("D"))], "Evidgate.OperatorSession"));
        SessionAntiforgeryDataProvider.PublishIssuance(http, sessionId);
        SessionAntiforgeryDataProvider.Issue(http, scope.ServiceProvider.GetRequiredService<IAntiforgery>(), lifetime);
        var cookies = ReadSetCookies(http);

        return new CanaryActor(
            OperatorClient, operatorId, null, null, OperatorCookie, token, PairCookies(cookies),
            Uri.UnescapeDataString(cookies[XsrfCookie]), CanaryEnvironment.OperatorOrigin);
    }

    private static DefaultHttpContext NewHttpContext(IServiceProvider services, string origin)
    {
        var uri = new Uri(origin);
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Scheme = "https";
        http.Request.Host = new HostString(uri.Host);

        return http;
    }

    private static Dictionary<string, string> ReadSetCookies(HttpContext http)
    {
        var cookies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in http.Response.Headers.SetCookie)
        {
            var pair = (line ?? string.Empty).Split(';', 2)[0];
            var split = pair.IndexOf('=', StringComparison.Ordinal);
            if (split > 0)
            {
                cookies[pair[..split]] = pair[(split + 1)..];
            }
        }

        return cookies;
    }

    private static string PairCookies(Dictionary<string, string> cookies) =>
        $"{AntiforgeryCookie}={cookies.GetValueOrDefault(AntiforgeryCookie, string.Empty)}; {XsrfCookie}={cookies[XsrfCookie]}";
}
