using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Identity.IntegrationTests.Hosted;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;
using static Identity.IntegrationTests.Operators.Http.TenantDirectoryTestSupport;

namespace Identity.IntegrationTests.SignUpSwitch;

/// <summary>
/// The operator route of the sign-up switch on PostgreSQL: who may read and set it, what one accepted change writes,
/// that every refusal writes nothing, and how the directory marks a self-made workspace. The switch is one row for
/// the whole platform, so every test takes its own copy of the database.
/// </summary>
[Trait("Category", "Docker")]
public sealed class SignUpSwitchRouteTests(DatabaseFixture fixture)
{
    private const string Route = "/internal/operator/sign-up/switch";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Open_AndClose_ByAStaffOperator_AreReadBackAndAuditedWithActorReasonAndBothCeilings()
    {
        await using var database = await fixture.CreateDedicatedAsync(Token);
        await using var world = await HostedWorld.CreateAsync(database);
        var openRequest = "sign-up-open-" + Guid.CreateVersion7().ToString("N");

        (await ReadAsync(world)).ShouldBe(new SwitchAnswer("closed", 0, 0, null, null, 0));

        using (var opened = await SetAsync(world, Body("open", 100, 10, "  pilot wave 1  "), "\"0\"", openRequest))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.OK);
            opened.Headers.ETag!.Tag.ShouldBe("\"1\"");
        }

        (await ReadAsync(world)).ShouldBe(new SwitchAnswer("open", 100, 10, "pilot wave 1", world.OperatorId, 1));

        // Both ends of the accepted range.
        using (var closed = await SetAsync(world, Body("closed", 100_000, 0, "abuse seen"), "\"1\""))
        {
            closed.StatusCode.ShouldBe(HttpStatusCode.OK);
            closed.Headers.ETag!.Tag.ShouldBe("\"2\"");
        }

        (await ReadAsync(world)).ShouldBe(new SwitchAnswer("closed", 100_000, 0, "abuse seen", world.OperatorId, 2));

        using (var stale = await SetAsync(world, Body("open", 5, 5, "late"), "\"1\""))
        {
            await ShouldRefuseAsync(stale, HttpStatusCode.PreconditionFailed, "precondition_failed");
        }

        (await ReadAsync(world)).Version.ShouldBe(2);
        (await world.ScalarAsync<string>(
            """
            select string_agg(concat_ws('|', action, reason, version, operator_id, actor, sign_up_max_total,
                                        sign_up_max_per_day, (request_id = @request)::text), ';' order by version)
              from public.platform_operator_audit
             where action like 'sign\_up.%'
            """,
            ("request", openRequest)))
            .ShouldBe(
                $"sign_up.open|pilot wave 1|1|{world.OperatorId:D}|{world.OperatorId:D}|100|10|true;"
                + $"sign_up.close|abuse seen|2|{world.OperatorId:D}|{world.OperatorId:D}|100000|0|false");
    }

    [Fact]
    public async Task ReadAndSet_ByAnyoneButARecentlySignedInOperator_AreRefusedAndWriteNothing()
    {
        await using var database = await fixture.CreateDedicatedAsync(Token);
        await using var world = await HostedWorld.CreateAsync(database);
        var admin = await world.Host.SignInMemberAsync(world.TenantClient, world.Org, world.Project, "tenant_admin");
        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            world.TenantClient, admin, world.Host.Clock.GetUtcNow().AddDays(1));
        using var worker = await world.CreateWorkerAsync();
        var workerToken = await world.WorkerTokenAsync(worker);

        foreach (var (actor, headers) in new (string, (string, string)[])[]
        {
            ("anonymous", []),
            ("tenant user", [("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie)]),
            ("API token", [("Authorization", "Bearer " + credentials.ApiToken)]),
            ("ingest token", [("Authorization", "Bearer " + credentials.IngestSecret)]),
            ("CI token", [("Authorization", "Bearer " + credentials.CiToken)]),
            ("hosted worker", [("Authorization", "Bearer " + workerToken)]),
        })
        {
            foreach (var method in (HttpMethod[])[HttpMethod.Get, HttpMethod.Post])
            {
                var body = method == HttpMethod.Post ? Body("open", 10, 10, actor) : null;
                using var request = Request(method, body, "\"0\"");
                request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
                foreach (var (name, value) in headers)
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }

                using var response = await world.OperatorClient.SendAsync(request, Token);
                await ShouldRefuseAsync(response, HttpStatusCode.Unauthorized, "unauthenticated");
            }
        }

        using (var forged = Request(HttpMethod.Post, Body("open", 10, 10, "no proof"), "\"0\""))
        {
            forged.Headers.Add("Cookie", world.Signed.CookieHeader);
            using var response = await world.OperatorClient.SendAsync(forged, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await OperatorSignInAge.AgeAsync(world.Host, world.Subject, TimeSpan.FromMinutes(16));
        using (var old = await SetAsync(world, Body("open", 10, 10, "old sign-in"), "\"0\""))
        {
            await ShouldRefuseAsync(old, HttpStatusCode.Forbidden, "sign_in_required");
        }

        await world.Host.DisableOperatorAsync(world.Subject);
        using (var disabled = await SetAsync(world, Body("open", 10, 10, "disabled"), "\"0\""))
        {
            await ShouldRefuseAsync(disabled, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        await ShouldBeUnwrittenAsync(world);
    }

    [Fact]
    public async Task Set_WithoutAReadRevisionOrWithABodyOutOfBounds_IsRefusedAndWritesNothing()
    {
        await using var database = await fixture.CreateDedicatedAsync(Token);
        await using var world = await HostedWorld.CreateAsync(database);
        using (var missing = await SetAsync(world, Body("open", 1, 1, "no tag"), ifMatch: null))
        {
            await ShouldRefuseAsync(missing, HttpStatusCode.PreconditionRequired, "precondition_required");
        }

        foreach (var tag in (string[])["0", "\"-1\"", "\"one\""])
        {
            using var malformed = await SetAsync(world, Body("open", 1, 1, "bad tag"), tag);
            await ShouldRefuseAsync(malformed, HttpStatusCode.BadRequest, "request_invalid");
        }

        foreach (var body in (string[])
        [
            "{}",
            "[]",
            """{"state":"open","reason":"ok"}""",
            """{"state":"open","max_total":1,"reason":"ok"}""",
            """{"state":"open","max_per_day":1,"reason":"ok"}""",
            """{"state":"open","max_total":1,"max_per_day":1}""",
            """{"state":"stopped","max_total":1,"max_per_day":1,"reason":"ok"}""",
            """{"state":true,"max_total":1,"max_per_day":1,"reason":"ok"}""",
            """{"state":"open","max_total":"1","max_per_day":1,"reason":"ok"}""",
            """{"state":"open","max_total":1.5,"max_per_day":1,"reason":"ok"}""",
            """{"state":"open","max_total":1,"max_per_day":null,"reason":"ok"}""",
            """{"state":"open","max_total":1,"max_per_day":1,"reason":"ok","extra":1}""",
            Body("open", -1, 1, "negative total"),
            Body("open", 100_001, 1, "total too high"),
            Body("open", 1, -1, "negative per day"),
            Body("open", 1, 100_001, "per day too high"),
            Body("open", 1, 1, "   "),
            Body("open", 1, 1, new string('a', 501)),
            Body("open", 1, 1, "bad\u0007reason"),
        ])
        {
            using var response = await SetAsync(world, body, "\"0\"");
            await ShouldRefuseAsync(response, HttpStatusCode.BadRequest, "request_invalid");
        }

        using (var huge = await SetAsync(world, Body("open", 1, 1, new string('a', 20_000)), "\"0\""))
        {
            await ShouldRefuseAsync(huge, HttpStatusCode.RequestEntityTooLarge, "payload_too_large");
        }

        await ShouldBeUnwrittenAsync(world);
    }

    [Fact]
    public async Task Directory_MarksOnlyTheSelfMadeOrganization()
    {
        await using var database = await fixture.CreateDedicatedAsync(Token);
        using var host = CreateHost(database);
        var selfMade = Guid.CreateVersion7();
        var staffMade = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        await SeedOrganizationAsync(host, selfMade, "self made", "s-" + selfMade.ToString("N"), []);
        await SeedOrganizationAsync(host, staffMade, "staff made", "o-" + staffMade.ToString("N"), []);
        await host.ExecuteOwnerSqlAsync(
            """
            insert into public."user" (id, email) values (@user, @email);
            insert into public.self_signup (id, org_id, user_id) values (@id, @org, @user)
            """,
            ("user", user), ("email", $"{user:N}@example.test"), ("id", Guid.CreateVersion7()), ("org", selfMade));
        var (client, signed) = await OperatorHttpSupportHelpers.SignInOperatorAsync(host);

        var answer = await GetOrgsAsync(client, signed);

        var flags = AssertDirectoryPageShape(answer).EnumerateArray().ToDictionary(
            item => item.GetProperty("id").GetGuid(), item => item.GetProperty("self_signed_up").GetBoolean());
        flags[selfMade].ShouldBeTrue(answer.Body);
        flags[staffMade].ShouldBeFalse(answer.Body);
    }

    private static string Body(string state, int maxTotal, int maxPerDay, string reason) =>
        new JsonObject
        {
            ["state"] = state,
            ["max_total"] = maxTotal,
            ["max_per_day"] = maxPerDay,
            ["reason"] = reason,
        }.ToJsonString();

    private static HttpRequestMessage Request(HttpMethod method, string? body, string? ifMatch)
    {
        var request = new HttpRequestMessage(method, Route);
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return request;
    }

    private static async Task<HttpResponseMessage> SetAsync(
        HostedWorld world, string body, string? ifMatch, string? requestId = null)
    {
        using var request = Request(HttpMethod.Post, body, ifMatch);
        request.Headers.Add("Cookie", world.Signed.CookieHeader);
        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        request.Headers.Add("X-XSRF-TOKEN", world.Signed.XsrfToken);
        if (requestId is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Request-Id", requestId);
        }

        return await world.OperatorClient.SendAsync(request, Token);
    }

    private static async Task<SwitchAnswer> ReadAsync(HostedWorld world)
    {
        using var response = await world.SendOperatorAsync(HttpMethod.Get, Route, world.Signed);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var body = JsonDocument.Parse(text);
        var root = body.RootElement;
        var answer = new SwitchAnswer(
            root.GetProperty("state").GetString()!,
            root.GetProperty("max_total").GetInt32(),
            root.GetProperty("max_per_day").GetInt32(),
            root.TryGetProperty("reason", out var reason) ? reason.GetString() : null,
            root.TryGetProperty("set_by", out var setBy) && setBy.ValueKind == JsonValueKind.String
                ? setBy.GetGuid()
                : null,
            root.GetProperty("version").GetInt32());
        response.Headers.ETag!.Tag.ShouldBe($"\"{answer.Version}\"");
        return answer;
    }

    private static async Task ShouldBeUnwrittenAsync(HostedWorld world)
    {
        (await world.ScalarAsync<long>("select count(*) from public.sign_up_switch")).ShouldBe(0);
        (await world.ScalarAsync<long>(
            "select count(*) from public.platform_operator_audit where action like 'sign\\_up.%'")).ShouldBe(0);
    }

    private static async Task ShouldRefuseAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var refusal = await AgentTestHarness.RefusalAsync(response, Token);
        refusal.Status.ShouldBe(status, refusal.Code);
        refusal.Code.ShouldBe(code);
    }

    private sealed record SwitchAnswer(
        string State, int MaxTotal, int MaxPerDay, string? Reason, Guid? SetBy, int Version);
}
