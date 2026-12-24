using System.Net;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.OperatorHttpSupportHelpers;

namespace Identity.IntegrationTests.Operators.Http;

/// <summary>
/// Who may not read or change an assignment, each refused before any write, and what a <c>billing:write</c> grant does
/// not open.
/// </summary>
[Trait("Category", "Docker")]
public sealed class PlanAccessTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("none")]
    [InlineData("read_scope")]
    [InlineData("requested")]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("other_organization")]
    [InlineData("other_operator")]
    public async Task WithoutALiveBillingGrantOnTheOrganization_AssignmentAndViewAreRefused(string scenario)
    {
        using var world = await PlanTestWorld.CreateAsync(
            fixture, scope: scenario == "read_scope" ? "project:read" : null);
        switch (scenario)
        {
            case "requested" or "expired" or "revoked":
                await SeedGrantAsync(
                    world.Host, world.Org, world.OperatorId, [world.Project], scenario, "billing:write");
                break;
            case "other_organization":
                var other = await SeedOrgAsync(world.Host, "other");
                var otherProject = await SeedProjectAsync(world.Host, other, "other-project");
                var otherAdmin = await world.Host.SignInMemberAsync(world.Tenant, other, otherProject);
                await world.ApprovedGrantAsync(other, otherProject, otherAdmin, "billing:write");
                break;
            case "other_operator":
                var colleague = "op-colleague-" + Guid.CreateVersion7().ToString("N")[..8];
                await world.Host.SeedOperatorAsync(colleague);
                await SeedGrantAsync(
                    world.Host, world.Org, await world.Host.OperatorIdAsync(colleague), [world.Project],
                    scope: "billing:write");
                break;
        }

        var plan = await world.PlanAsync(100);
        var assigned = await world.AssignAsync(plan);
        var viewed = await world.ViewAsync();

        assigned.Status.ShouldBe(HttpStatusCode.Forbidden, assigned.Body);
        assigned.ErrorCode.ShouldBe("no_support_grant");
        viewed.Status.ShouldBe(HttpStatusCode.Forbidden, viewed.Body);
        await ShouldHaveWrittenNothingAsync(world);
        // The tenant is told of a refused use under a grant it approved: one event per grant and minute.
        (await world.ScalarAsync<long>(
            """
            select count(*) from public.security_event
             where org_id = @org and type = 'support_access' and details->>'outcome' = 'refused'
            """,
            ("org", world.Org))).ShouldBe(scenario is "read_scope" or "expired" or "revoked" ? 1L : 0L);
    }

    [Fact]
    public async Task AReplayAfterTheGrantIsRevoked_IsRefused()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var plan = await world.PlanAsync(100);
        var key = Guid.CreateVersion7().ToString("D");
        var first = await world.AssignAsync(plan, key: key);
        first.Status.ShouldBe(HttpStatusCode.OK, first.Body);
        using var revoked = await RevokeAsync(world.Tenant, world.Admin, world.GrantId);
        revoked.StatusCode.ShouldBe(HttpStatusCode.OK, await revoked.Content.ReadAsStringAsync(Token));

        var replay = await world.AssignAsync(plan, key: key);

        replay.Status.ShouldBe(HttpStatusCode.Forbidden, replay.Body);
        replay.ErrorCode.ShouldBe("no_support_grant");
        (await world.AssignmentCountAsync()).ShouldBe(1L);
    }

    [Fact]
    public async Task WithSupportAccessSwitchedOff_AssignmentAndViewAreRefused()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture, withDataConnection: false);
        var plan = await world.PlanAsync(100);

        var assigned = await world.AssignAsync(plan);
        var viewed = await world.ViewAsync();

        assigned.Status.ShouldBe(HttpStatusCode.Forbidden, assigned.Body);
        viewed.Status.ShouldBe(HttpStatusCode.Forbidden, viewed.Body);
        await ShouldHaveWrittenNothingAsync(world);
    }

    [Theory]
    [InlineData(null, HttpStatusCode.PreconditionRequired)]
    [InlineData("\"not-a-revision\"", HttpStatusCode.BadRequest)]
    public async Task AWriteWithoutAUsableIfMatch_ChangesNothing(string? ifMatch, HttpStatusCode expected)
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var plan = await world.PlanAsync(100);
        var code = PlanTestWorld.NewCode();

        var published = await world.SendAsync(
            HttpMethod.Put, $"/internal/operator/plans/{code}", PlanTestWorld.Terms(1), ifMatch);
        var assigned = await world.SendAsync(
            HttpMethod.Put,
            PlanTestWorld.AssignmentPath(world.Org),
            $$"""{"plan_revision_id":"{{plan:D}}"}""",
            ifMatch,
            Guid.CreateVersion7().ToString("D"));

        published.Status.ShouldBe(expected, published.Body);
        assigned.Status.ShouldBe(expected, assigned.Body);
        await ShouldHaveWrittenNothingAsync(world);
        (await world.ScalarAsync<long>(
            "select count(*) from public.usage_plan_revision where code = @code", ("code", code))).ShouldBe(0L);
    }

    [Theory]
    [InlineData("assign")]
    [InlineData("view")]
    [InlineData("publish")]
    public async Task ASignInOlderThanFifteenMinutes_IsRefused(string action)
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var plan = await world.PlanAsync(100);
        var code = PlanTestWorld.NewCode();
        await OperatorSignInAge.AgeAsync(world.Host, world.Subject, TimeSpan.FromMinutes(16));

        var answer = action switch
        {
            "assign" => await world.AssignAsync(plan),
            "view" => await world.ViewAsync(),
            _ => await world.PublishAsync(code, PlanTestWorld.Terms(1)),
        };

        answer.Status.ShouldBe(HttpStatusCode.Forbidden, answer.Body);
        answer.ErrorCode.ShouldBe("sign_in_required");
        await ShouldHaveWrittenNothingAsync(world);
        (await world.ScalarAsync<long>(
            "select count(*) from public.usage_plan_revision where code = @code", ("code", code))).ShouldBe(0L);
    }

    [Theory]
    [InlineData("anonymous")]
    [InlineData("tenant_admin")]
    [InlineData("ci_token")]
    [InlineData("api_token")]
    public async Task ACallerWithoutAnOperatorSession_IsRefused(string caller)
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var plan = await world.PlanAsync(100);
        var minted = await OperatorHttpTenantCredentials.MintAsync(
            world.Tenant, world.Admin, DateTimeOffset.UtcNow.AddHours(1));

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Put })
        {
            using var request = new HttpRequestMessage(method, PlanTestWorld.AssignmentPath(world.Org));
            if (caller == "tenant_admin")
            {
                request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + world.Admin.SessionCookie);
                request.Headers.Add("X-Evidgate-Org", world.Org.ToString("D"));
            }
            else if (caller != "anonymous")
            {
                request.Headers.Authorization = new(
                    "Bearer", caller == "ci_token" ? minted.CiToken : minted.ApiToken);
            }

            if (method == HttpMethod.Put)
            {
                request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
                request.Headers.TryAddWithoutValidation("If-Match", PlanTestWorld.NoRevision);
                request.Headers.Add("Idempotency-Key", Guid.CreateVersion7().ToString("D"));
                request.Content = new StringContent(
                    $$"""{"plan_revision_id":"{{plan:D}}"}""", System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await world.Client.SendAsync(request, Token);
            ((int)response.StatusCode).ShouldBeOneOf(401, 403);
        }

        await ShouldHaveWrittenNothingAsync(world);
    }

    [Fact]
    public async Task AnotherHost_DoesNotServeThePlanRoutes()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var plan = await world.PlanAsync(100);
        using var elsewhere = world.Host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://not-the-operator.evidgate.test", UriKind.Absolute),
            AllowAutoRedirect = false,
            HandleCookies = false,
        });

        var assigned = await world.SendAsync(
            HttpMethod.Put,
            PlanTestWorld.AssignmentPath(world.Org),
            $$"""{"plan_revision_id":"{{plan:D}}"}""",
            PlanTestWorld.NoRevision,
            Guid.CreateVersion7().ToString("D"),
            elsewhere);

        assigned.Status.ShouldBe(HttpStatusCode.NotFound, assigned.Body);
        await ShouldHaveWrittenNothingAsync(world);
    }

    [Fact]
    public async Task ABillingGrant_OpensNoOtherOperatorRouteOfTheOrganization()
    {
        using var world = await PlanTestWorld.CreateAsync(fixture);
        var reads = 0;

        foreach (var endpoint in OperatorHttpRoutes.Discover(world.Host))
        {
            var template = OperatorHttpRoutes.TemplateOf(endpoint);
            if (OperatorHttpRoutes.MethodOf(endpoint) != "GET"
                || !template.Contains("/orgs/{", StringComparison.Ordinal)
                || template.EndsWith("/plan-assignment", StringComparison.Ordinal))
            {
                continue;
            }

            var path = System.Text.RegularExpressions.Regex.Replace(template, @"\{[^}]+\}", world.Org.ToString("D"));
            var answer = await world.SendAsync(HttpMethod.Get, path);
            answer.Status.ShouldBe(HttpStatusCode.Forbidden, $"{template} under a billing grant: {answer.Body}");
            reads++;
        }

        reads.ShouldBeGreaterThan(0, "the operator ingress declares tenant reads");
        (await AuditCountAsync(world.Host, world.Org)).ShouldBe(0L, "no support read is recorded for a refused read");
    }

    private static async Task ShouldHaveWrittenNothingAsync(PlanTestWorld world)
    {
        (await world.AssignmentCountAsync()).ShouldBe(0L);
        (await world.CounterCountAsync()).ShouldBe(0L);
        (await AuditCountAsync(world.Host, world.Org, "plan.assign")).ShouldBe(0L);
    }
}
