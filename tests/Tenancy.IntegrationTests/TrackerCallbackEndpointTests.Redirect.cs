using System.Net;
using System.Net.Http.Headers;
using Evidgate.BuildingBlocks.Pipeline.Authorization;
using Evidgate.BuildingBlocks.SharedKernel.Api;
using Evidgate.BuildingBlocks.SharedKernel.Results;
using Shouldly;
using Xunit;

namespace Tenancy.IntegrationTests;

/// <summary>
/// The browser's return from a tracker consent over the real host: a navigation gets one 302 built only from the
/// consumed consent (or the fixed incomplete page), while JSON callers keep the unchanged envelope and statuses.
/// </summary>
public sealed partial class TrackerCallbackEndpointTests
{
    private const string IncompletePath = "/tracker-connection-incomplete";
    private const string SessionRefusalHeader = "X-Test-Session-Refusal";

    [Fact]
    public async Task Callback_BrowserSuccess_RedirectsToTheTrackersPageWithConnected()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-ok");
        var state = await StartConsentAsync(world, tenant);
        var attackerOrg = Guid.NewGuid();
        var attackerProject = Guid.NewGuid();
        var extra = $"&org={attackerOrg:D}&project={attackerProject:D}&return_url={Uri.EscapeDataString("https://attacker.test/landing")}&tracker=evil&consent=evil";
        Action<HttpRequestHeaders> hostile = headers =>
        {
            CallerHeaders(tenant.User, "text/html")(headers);
            headers.TryAddWithoutValidation("X-Forwarded-Host", "attacker.test");
        };

        var answer = await SendCallbackAsync(world, hostile, state, extraQuery: extra);

        var location = TrackersPath(tenant.Org, tenant.Project, "linear", "connected");
        ShouldRedirectTo(answer, location);
        var raw = answer.Headers.Location?.OriginalString ?? string.Empty;
        raw.Contains(state, StringComparison.Ordinal).ShouldBeFalse("the state is not echoed");
        raw.Contains("provider-code", StringComparison.Ordinal).ShouldBeFalse("the code is not echoed");
        raw.Contains(attackerOrg.ToString("D"), StringComparison.Ordinal).ShouldBeFalse("a hostile org is ignored");
        raw.Contains(attackerProject.ToString("D"), StringComparison.Ordinal).ShouldBeFalse("a hostile project is ignored");
        raw.Contains("attacker.test", StringComparison.Ordinal).ShouldBeFalse("a hostile host or URL is ignored");
        foreach (var canary in world.Canaries)
        {
            raw.Contains(canary, StringComparison.Ordinal).ShouldBeFalse("a canary is in Location");
        }

        answer.Body.GetRawText().ShouldBe("{}");
        (await CountAsync(world, "tracker_connection", tenant.Org, $"project_id = '{tenant.Project:D}' and state = 'active'")).ShouldBe(1);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is not null")).ShouldBe(1);
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("*/*")]
    [InlineData("text/html;q=0")]
    public async Task Callback_AcceptWithoutTextHtml_KeepsTheJsonAnswer(string accept)
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-json");
        var state = await StartConsentAsync(world, tenant);

        var answer = await SendCallbackAsync(world, CallerHeaders(tenant.User, accept), state);

        answer.Status.ShouldBe(HttpStatusCode.OK);
        answer.Headers.Location.ShouldBeNull();
        answer.Text("provider").ShouldBe("linear");
        answer.Text("state").ShouldBe("active");
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is not null")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserDecline_RedirectsWithCancelledAndStoresNothing()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-deny");
        var state = await StartConsentAsync(world, tenant);

        var answer = await BrowserCallbackAsync(world, tenant, state, providerError: "access_denied");

        ShouldRedirectTo(answer, TrackersPath(tenant.Org, tenant.Project, "linear", "cancelled"));
        (await CountAsync(world, "tracker_connection", tenant.Org)).ShouldBe(0);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is not null")).ShouldBe(1);
        world.Provider.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Callback_BrowserExchangeFailure_RedirectsWithFailed()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-fail");
        var state = await StartConsentAsync(world, tenant);
        world.Provider.FailExchange = true;

        var answer = await BrowserCallbackAsync(world, tenant, state);

        ShouldRedirectTo(answer, TrackersPath(tenant.Org, tenant.Project, "linear", "failed"));
        (await CountAsync(world, "tracker_connection", tenant.Org)).ShouldBe(0);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is not null")).ShouldBe(1);
        world.Provider.Requests.Count.ShouldBe(1);

        var jsonTenant = await NewTenantAsync(world, "tracker-json-fail");
        var jsonState = await StartConsentAsync(world, jsonTenant);
        var json = await CallbackAsync(world, jsonTenant, jsonState);
        json.Status.ShouldBe(HttpStatusCode.BadRequest);
        json.ErrorCode.ShouldBe(ApiErrorCode.TrackerExchangeFailed);
    }

    [Fact]
    public async Task Callback_BrowserUnknownState_RedirectsToIncomplete()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-unknown");
        var unknown = $"{tenant.Org:D}.{Guid.NewGuid():N}";

        var answer = await BrowserCallbackAsync(world, tenant, unknown);

        ShouldRedirectTo(answer, IncompletePath);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await CallbackAsync(world, tenant, unknown);
        json.Status.ShouldBe(HttpStatusCode.BadRequest);
        json.ErrorCode.ShouldBe(ApiErrorCode.TrackerConsentInvalid);
    }

    [Fact]
    public async Task Callback_BrowserReplay_RedirectsToIncompleteAndConsumesTheStateOnce()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-replay");
        var state = await StartConsentAsync(world, tenant);

        var first = await BrowserCallbackAsync(world, tenant, state);
        ShouldRedirectTo(first, TrackersPath(tenant.Org, tenant.Project, "linear", "connected"));

        var second = await BrowserCallbackAsync(world, tenant, state);

        ShouldRedirectTo(second, IncompletePath);
        (await CountAsync(world, "tracker_connection", tenant.Org)).ShouldBe(1);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is not null")).ShouldBe(1);
        world.Provider.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserOtherMemberState_RedirectsToIncompleteAndLeavesConsentUnconsumed()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-other");
        var state = await StartConsentAsync(world, tenant);
        var other = await RegistryApi.AddMemberAsync(_fixture, world.Database, tenant.Org, "tenant_admin");

        var answer = await SendCallbackAsync(world, CallerHeaders(other, "text/html"), state);

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(world, CallerHeaders(other, "application/json"), state);
        json.Status.ShouldBe(HttpStatusCode.Forbidden);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserWrongProvider_RedirectsToIncompleteAndLeavesConsentUnconsumed()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-provider");
        var state = await StartConsentAsync(world, tenant);

        var answer = await SendCallbackAsync(world, CallerHeaders(tenant.User, "text/html"), state, provider: "jira_cloud");

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(world, CallerHeaders(tenant.User, "application/json"), state, provider: "jira_cloud");
        json.Status.ShouldBe(HttpStatusCode.BadRequest);
        json.ErrorCode.ShouldBe(ApiErrorCode.TrackerConsentInvalid);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Theory]
    [InlineData(ApiErrorCode.SessionExpired)]
    [InlineData(ApiErrorCode.SessionRevoked)]
    public async Task Callback_BrowserRefusedSession_RedirectsToIncompleteAndLeavesConsentUnconsumed(string refusal)
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-refused");
        var state = await StartConsentAsync(world, tenant);

        var answer = await SendCallbackAsync(world, CallerHeaders(tenant.User, "text/html", refusal), state);

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(world, CallerHeaders(tenant.User, "application/json", refusal), state);
        json.Status.ShouldBe(HttpStatusCode.Unauthorized);
        json.ErrorCode.ShouldBe(refusal);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserAbsentSession_RedirectsToIncomplete()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-nosession");
        var state = await StartConsentAsync(world, tenant);

        var answer = await SendCallbackAsync(world, CallerHeaders(user: null, "text/html"), state);

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(world, CallerHeaders(user: null, "application/json"), state);
        json.Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserStateNamingNoOrg_RedirectsToIncomplete()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-noorg");
        await StartConsentAsync(world, tenant);

        var answer = await BrowserCallbackAsync(world, tenant, "not-an-org-state");

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(world, CallerHeaders(tenant.User, "application/json"), "not-an-org-state");
        json.Status.ShouldBe(HttpStatusCode.Unauthorized);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserRemovedMember_RedirectsToIncompleteAndLeavesConsentUnconsumed()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-removed");
        var state = await StartConsentAsync(world, tenant);
        await _fixture.ExecuteAsync(
            world.Database,
            $"update public.membership set status = 'removed' where org_id = '{tenant.Org:D}' and user_id = '{tenant.User:D}'");

        var answer = await SendCallbackAsync(world, CallerHeaders(tenant.User, "text/html"), state);

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        (await CountAsync(world, "tracker_connection", tenant.Org)).ShouldBe(0);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(world, CallerHeaders(tenant.User, "application/json"), state);
        json.Status.ShouldBe(HttpStatusCode.Forbidden);
        json.ErrorCode.ShouldBe("forbidden");
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Fact]
    public async Task Callback_BrowserDisabledAccount_RedirectsToIncompleteAndLeavesConsentUnconsumed()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-disabled");
        var state = await StartConsentAsync(world, tenant);

        var answer = await SendCallbackAsync(
            world, CallerHeaders(tenant.User, "text/html", ApiErrorCode.AccountDisabled), state);

        ShouldRedirectTo(answer, IncompletePath);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
        (await CountAsync(world, "tracker_connection", tenant.Org)).ShouldBe(0);
        world.Provider.Requests.ShouldBeEmpty();

        var json = await SendCallbackAsync(
            world, CallerHeaders(tenant.User, "application/json", ApiErrorCode.AccountDisabled), state);
        json.Status.ShouldBe(HttpStatusCode.Forbidden);
        json.ErrorCode.ShouldBe(ApiErrorCode.AccountDisabled);
        (await CountAsync(world, "tracker_oauth_state", tenant.Org, "consumed_at is null")).ShouldBe(1);
    }

    [Fact]
    public async Task OtherAuthoringRoute_BrowserNavigation_KeepsItsJsonRefusal()
    {
        await using var world = await StartAsync();
        var tenant = await NewTenantAsync(world, "tracker-browser-scope");
        var withoutRole = await RegistryApi.AddMemberAsync(_fixture, world.Database, tenant.Org, roleCode: null);

        var anonymous = await SendListAsync(world, tenant.Project, CallerHeaders(user: null, "text/html"));
        anonymous.Status.ShouldBe(HttpStatusCode.Unauthorized);

        var expired = await SendListAsync(
            world, tenant.Project, CallerHeaders(tenant.User, "text/html", ApiErrorCode.SessionExpired));
        expired.Status.ShouldBe(HttpStatusCode.Unauthorized);
        expired.ErrorCode.ShouldBe(ApiErrorCode.SessionExpired);

        Action<HttpRequestHeaders> member = headers =>
        {
            TenancyApiFactory.Resolved(user: withoutRole, orgHeader: tenant.Org)(headers);
            headers.TryAddWithoutValidation("Accept", "text/html");
        };
        var forbidden = await SendListAsync(world, tenant.Project, member);
        forbidden.Status.ShouldBe(HttpStatusCode.Forbidden);
    }

    private static string TrackersPath(Guid org, Guid project, string provider, string consent) =>
        $"/orgs/{org:D}/projects/{project:D}/trackers?tracker={provider}&consent={consent}";

    private static void ShouldRedirectTo(ApiAnswer answer, string location)
    {
        answer.Status.ShouldBe(HttpStatusCode.Found);
        answer.Headers.Location?.OriginalString.ShouldBe(location);
        (answer.Headers.CacheControl?.NoStore ?? false).ShouldBeTrue();
        answer.Headers.TryGetValues("Referrer-Policy", out var referrer).ShouldBeTrue();
        referrer.ShouldBe(["no-referrer"]);
    }

    private static Action<HttpRequestHeaders> CallerHeaders(Guid? user, string? accept = null, string? refusal = null)
    {
        var resolved = TenancyApiFactory.Resolved(user: user);
        return headers =>
        {
            resolved(headers);
            if (accept is not null)
            {
                headers.TryAddWithoutValidation("Accept", accept);
            }

            if (refusal is not null)
            {
                headers.Add(SessionRefusalHeader, refusal);
            }
        };
    }

    private static Task<ApiAnswer> BrowserCallbackAsync(
        World world,
        Tenant tenant,
        string state,
        string? providerError = null,
        string extraQuery = "",
        string provider = "linear") =>
        SendCallbackAsync(world, CallerHeaders(tenant.User, "text/html"), state, providerError, extraQuery, provider);

    private static Task<ApiAnswer> SendCallbackAsync(
        World world,
        Action<HttpRequestHeaders> headers,
        string state,
        string? providerError = null,
        string extraQuery = "",
        string provider = "linear") =>
        world.Client.SendAsync(
            HttpMethod.Get,
            $"/v1/tracker-connections/{provider}/callback?state={Uri.EscapeDataString(state)}"
            + (providerError is null ? "&code=provider-code" : $"&error={Uri.EscapeDataString(providerError)}")
            + extraQuery,
            headers);

    private static Task<ApiAnswer> SendListAsync(World world, Guid project, Action<HttpRequestHeaders> headers) =>
        world.Client.SendAsync(HttpMethod.Get, $"/v1/projects/{project}/tracker-connections", headers);

    /// <summary>Refuses a request carrying the test refusal header the way an expired, revoked or disabled account does.</summary>
    private sealed class SessionRefusalAuthenticator : ICallerAuthenticator, ICallerRefusalAuthenticator
    {
        public ValueTask<AuthenticatedCaller?> AuthenticateAsync(ICallerRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult<AuthenticatedCaller?>(null);

        public ValueTask<Error?> RefuseAsync(ICallerRequest request, CancellationToken cancellationToken)
        {
            var code = request.Header(SessionRefusalHeader) switch
            {
                ApiErrorCode.SessionExpired => ApiErrorCode.SessionExpired,
                ApiErrorCode.SessionRevoked => ApiErrorCode.SessionRevoked,
                ApiErrorCode.AccountDisabled => ApiErrorCode.AccountDisabled,
                _ => null,
            };
            if (code is null)
            {
                return ValueTask.FromResult<Error?>(null);
            }

            var status = code == ApiErrorCode.AccountDisabled ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized;
            return ValueTask.FromResult<Error?>(new Error(code, "the presented session credential cannot be used", (int)status));
        }
    }
}
