using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>
/// The operator route of the hosted execution stop switch on PostgreSQL: who may set it, what one accepted change
/// writes, and that every refusal writes nothing.
/// </summary>
[Trait("Category", "Docker")]
public sealed class HostedExecutionSwitchRouteTests(DatabaseFixture fixture)
{
    private const string Route = "/internal/operator/hosted-execution/switch";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stop_AndReopen_ByAStaffOperator_AreEachVersionedAndAuditedWithActorAndReason()
    {
        await using var world = await CreateWorldAsync();
        var stopRequest = "switch-stop-" + Guid.CreateVersion7().ToString("N");

        var unset = await ReadAsync(world);
        unset.State.ShouldBe("stopped");
        unset.Version.ShouldBe(0);

        using (var stopped = await SetAsync(world, "stopped", "  incident 7  ", "\"0\"", stopRequest))
        {
            stopped.StatusCode.ShouldBe(HttpStatusCode.OK);
            stopped.Headers.ETag!.Tag.ShouldBe("\"1\"");
        }

        var after = await ReadAsync(world);
        after.ShouldBe(("stopped", "incident 7", world.OperatorId, 1));
        using (var opened = await SetAsync(world, "open", "guests destroyed", "\"1\""))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await ReadAsync(world)).ShouldBe(("open", "guests destroyed", world.OperatorId, 2));
        using (var stale = await SetAsync(world, "stopped", "late", "\"1\""))
        {
            await ShouldRefuseAsync(stale, HttpStatusCode.PreconditionFailed, "precondition_failed");
        }

        (await world.ScalarAsync<string>(
            """
            select string_agg(concat_ws('|', action, reason, version, operator_id, actor,
                                        (request_id = @request)::text), ';' order by version)
              from public.platform_operator_audit
             where operator_id = @operator and action like 'hosted\_execution.%'
            """,
            ("operator", world.OperatorId), ("request", stopRequest)))
            .ShouldBe(
                $"hosted_execution.stop|incident 7|1|{world.OperatorId:D}|{world.OperatorId:D}|true;"
                + $"hosted_execution.open|guests destroyed|2|{world.OperatorId:D}|{world.OperatorId:D}|false");
    }

    [Fact]
    public async Task Set_ByAnyoneButARecentlySignedInOperator_IsRefusedAndWritesNothing()
    {
        await using var world = await CreateWorldAsync();
        var admin = await world.Host.SignInMemberAsync(world.TenantClient, world.Org, world.Project, "tenant_admin");
        var credentials = await OperatorHttpTenantCredentials.MintAsync(
            world.TenantClient, admin, world.Host.Clock.GetUtcNow().AddDays(1));
        using var worker = await world.CreateWorkerAsync();
        var workerToken = await world.WorkerTokenAsync(worker);
        var auditBefore = await SwitchAuditsAsync(world);

        foreach (var (actor, headers) in new (string, (string, string)[])[]
        {
            ("anonymous", []),
            ("tenant admin cookie", [("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie)]),
            ("API token", [("Authorization", "Bearer " + credentials.ApiToken)]),
            ("ingest token", [("Authorization", "Bearer " + credentials.IngestSecret)]),
            ("hosted worker", [("Authorization", "Bearer " + workerToken)]),
        })
        {
            using var request = Request(HttpMethod.Post, Body("open", actor), "\"0\"");
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            foreach (var (name, value) in headers)
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }

            using var response = await world.OperatorClient.SendAsync(request, Token);
            await ShouldRefuseAsync(response, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        using (var forged = Request(HttpMethod.Post, Body("open", "no proof"), "\"0\""))
        {
            forged.Headers.Add("Cookie", world.Signed.CookieHeader);
            using var response = await world.OperatorClient.SendAsync(forged, Token);
            response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        await OperatorSignInAge.AgeAsync(world.Host, world.Subject, TimeSpan.FromMinutes(16));
        using (var stale = await SetAsync(world, "open", "old sign-in", "\"0\""))
        {
            await ShouldRefuseAsync(stale, HttpStatusCode.Forbidden, "sign_in_required");
        }

        await world.Host.DisableOperatorAsync(world.Subject);
        using (var disabled = await SetAsync(world, "open", "disabled", "\"0\""))
        {
            await ShouldRefuseAsync(disabled, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        (await world.ScalarAsync<long>("select count(*) from public.hosted_execution_switch")).ShouldBe(0);
        (await SwitchAuditsAsync(world)).ShouldBe(auditBefore);
    }

    [Fact]
    public async Task Set_WithoutAReadRevisionOrAValidBody_IsRefusedAndWritesNothing()
    {
        await using var world = await CreateWorldAsync();
        using (var missing = await SetAsync(world, "open", "no tag", ifMatch: null))
        {
            await ShouldRefuseAsync(missing, HttpStatusCode.PreconditionRequired, "precondition_required");
        }

        foreach (var tag in (string[])["0", "\"-1\"", "\"one\""])
        {
            using var malformed = await SetAsync(world, "open", "bad tag", tag);
            await ShouldRefuseAsync(malformed, HttpStatusCode.BadRequest, "request_invalid");
        }

        foreach (var body in (string[])
        [
            "{}",
            "[]",
            """{"state":"open"}""",
            """{"state":"paused","reason":"ok"}""",
            """{"state":true,"reason":"ok"}""",
            """{"state":"open","reason":"   "}""",
            """{"state":"open","reason":"ok","extra":1}""",
            Body("open", new string('a', 501)),
            Body("open", "bad\u0007reason"),
        ])
        {
            using var request = Request(HttpMethod.Post, body, "\"0\"");
            Sign(request, world.Signed);
            using var response = await world.OperatorClient.SendAsync(request, Token);
            await ShouldRefuseAsync(response, HttpStatusCode.BadRequest, "request_invalid");
        }

        (await world.ScalarAsync<long>("select count(*) from public.hosted_execution_switch")).ShouldBe(0);
    }

    // The switch is one row for the whole platform, so each test starts from a deployment that never set it.
    private async Task<HostedWorld> CreateWorldAsync()
    {
        var world = await HostedWorld.CreateAsync(fixture);
        await world.Host.ExecuteOwnerSqlAsync("delete from public.hosted_execution_switch");
        return world;
    }

    private static string Body(string state, string reason) =>
        new JsonObject { ["state"] = state, ["reason"] = reason }.ToJsonString();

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

    private static void Sign(HttpRequestMessage request, SignedInOperator signed)
    {
        request.Headers.Add("Cookie", signed.CookieHeader);
        request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
        request.Headers.Add("X-XSRF-TOKEN", signed.XsrfToken);
    }

    private static async Task<HttpResponseMessage> SetAsync(
        HostedWorld world, string state, string reason, string? ifMatch, string? requestId = null)
    {
        using var request = Request(HttpMethod.Post, Body(state, reason), ifMatch);
        Sign(request, world.Signed);
        if (requestId is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Request-Id", requestId);
        }

        return await world.OperatorClient.SendAsync(request, Token);
    }

    private static async Task<(string State, string? Reason, Guid? SetBy, int Version)> ReadAsync(HostedWorld world)
    {
        using var response = await world.SendOperatorAsync(HttpMethod.Get, Route, world.Signed);
        var text = await response.Content.ReadAsStringAsync(Token);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        using var body = JsonDocument.Parse(text);
        var root = body.RootElement;
        return (
            root.GetProperty("state").GetString()!,
            root.TryGetProperty("reason", out var reason) ? reason.GetString() : null,
            root.TryGetProperty("set_by", out var setBy) && setBy.ValueKind == JsonValueKind.String
                ? setBy.GetGuid()
                : null,
            root.GetProperty("version").GetInt32());
    }

    private static Task<long> SwitchAuditsAsync(HostedWorld world) =>
        world.ScalarAsync<long>(
            "select count(*) from public.platform_operator_audit where action like 'hosted\\_execution.%'");

    private static async Task ShouldRefuseAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var refusal = await AgentTestHarness.RefusalAsync(response, Token);
        refusal.Status.ShouldBe(status, refusal.Code);
        refusal.Code.ShouldBe(code);
    }
}
