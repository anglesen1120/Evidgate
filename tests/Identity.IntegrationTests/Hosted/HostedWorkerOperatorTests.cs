using System.Net;
using System.Text.Json;
using Evidgate.Modules.Identity.Sessions.Http;
using Evidgate.Testing;
using Identity.IntegrationTests.Agents;
using Identity.IntegrationTests.Operators.Http;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Hosted;

/// <summary>The operator's create, list and revoke of hosted workers, its refusals and its platform trail.</summary>
[Trait("Category", "Docker")]
public sealed class HostedWorkerOperatorTests(DatabaseFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_answers_the_private_key_once_and_keeps_only_the_public_key()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        var requestId = "hosted-create-" + Guid.CreateVersion7().ToString("N");

        using var created = await world.SendOperatorAsync(
            HttpMethod.Post, HostedWorld.Workers, world.Signed, HostedWorld.CreateBody("  runner one  ", 24), requestId);

        var text = await created.Content.ReadAsStringAsync(Token);
        created.StatusCode.ShouldBe(HttpStatusCode.OK, text);
        OperatorHttpTestHost.ShouldBeNoStore(created);
        using var body = JsonDocument.Parse(text);
        var id = body.RootElement.GetProperty("id").GetGuid();
        var pem = body.RootElement.GetProperty("private_key").GetString()!;
        body.RootElement.GetProperty("name").GetString().ShouldBe("runner one");
        (body.RootElement.GetProperty("expires_at").GetDateTimeOffset()
            - body.RootElement.GetProperty("created_at").GetDateTimeOffset()).ShouldBe(TimeSpan.FromHours(24));

        using var key = System.Security.Cryptography.ECDsa.Create();
        key.ImportFromPem(pem);
        (await world.ScalarAsync<string>(
            "select encode(public_key, 'base64') from public.hosted_worker where id = @id", ("id", id)))
            .ReplaceLineEndings(string.Empty)
            .ShouldBe(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));

        using var list = await world.SendOperatorAsync(HttpMethod.Get, HostedWorld.Workers, world.Signed);
        var listed = await list.Content.ReadAsStringAsync(Token);
        list.StatusCode.ShouldBe(HttpStatusCode.OK, listed);
        listed.ShouldNotContain("private_key");
        listed.ShouldNotContain(AgentTestHarness.KeySlice(pem));
        var item = ItemOf(listed, id);
        item.GetProperty("state").GetString().ShouldBe("active");
        item.GetProperty("name").GetString().ShouldBe("runner one");

        (await world.ScalarAsync<long>(
            "select count(*) from public.platform_operator_audit where hosted_worker_id = @id "
            + "and action = 'hosted_worker.create' and operator_id = @op and request_id = @request",
            ("id", id), ("op", world.OperatorId), ("request", requestId))).ShouldBe(1L);
    }

    [Fact]
    public async Task Revoke_is_recorded_once_repeats_quietly_and_an_unknown_worker_is_not_found()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();

        using var first = await world.RevokeAsync(worker.Id);
        first.StatusCode.ShouldBe(HttpStatusCode.OK, await first.Content.ReadAsStringAsync(Token));
        using var second = await world.RevokeAsync(worker.Id);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);

        using var list = await world.SendOperatorAsync(HttpMethod.Get, HostedWorld.Workers, world.Signed);
        var item = ItemOf(await list.Content.ReadAsStringAsync(Token), worker.Id);
        item.GetProperty("state").GetString().ShouldBe("revoked");
        item.GetProperty("revoked_at").ValueKind.ShouldBe(JsonValueKind.String);
        (await world.ScalarAsync<long>(
            "select count(*) from public.platform_operator_audit where hosted_worker_id = @id "
            + "and action = 'hosted_worker.revoke'",
            ("id", worker.Id))).ShouldBe(1L);

        using var unknown = await world.RevokeAsync(Guid.CreateVersion7());
        await AssertRefusalAsync(unknown, HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task Anyone_but_a_recently_signed_in_operator_is_refused_and_nothing_changes()
    {
        await using var world = await HostedWorld.CreateAsync(fixture);
        using var worker = await world.CreateWorkerAsync();
        var admin = await world.Host.SignInMemberAsync(world.TenantClient, world.Org, world.Project, "tenant_admin");

        foreach (var (method, path, body) in Calls(worker.Id))
        {
            using (var anonymous = await world.SendOperatorAsync(method, path, signed: null, body))
            {
                anonymous.StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
            }

            using var request = new HttpRequestMessage(method, path);
            request.Headers.Add("Cookie", SessionCookieNames.Session + "=" + admin.SessionCookie);
            request.Headers.Add("Origin", OperatorHttpTestHost.Origin);
            using var member = await world.OperatorClient.SendAsync(request, Token);
            member.StatusCode.ShouldBeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        }

        await OperatorSignInAge.AgeAsync(world.Host, world.Subject, TimeSpan.FromMinutes(16));
        foreach (var (method, path, body) in Calls(worker.Id))
        {
            using var old = await world.SendOperatorAsync(method, path, world.Signed, body);
            await AssertRefusalAsync(old, HttpStatusCode.Forbidden, "sign_in_required");
        }

        await world.Host.DisableOperatorAsync(world.Subject);
        foreach (var (method, path, body) in Calls(worker.Id))
        {
            using var disabled = await world.SendOperatorAsync(method, path, world.Signed, body);
            await AssertRefusalAsync(disabled, HttpStatusCode.Unauthorized, "unauthenticated");
        }

        (await world.ScalarAsync<long>(
            "select count(*) from public.hosted_worker where created_by = @op and state = 'active'",
            ("op", world.OperatorId))).ShouldBe(1L);
        (await world.ScalarAsync<long>(
            "select count(*) from public.platform_operator_audit where operator_id = @op "
            + "and action like 'hosted\\_worker.%'",
            ("op", world.OperatorId))).ShouldBe(1L);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"name":"a"}""")]
    [InlineData("""{"name":"   ","valid_hours":1}""")]
    [InlineData("""{"name":"a\u0007b","valid_hours":1}""")]
    [InlineData("""{"name":"a","valid_hours":0}""")]
    [InlineData("""{"name":"a","valid_hours":8761}""")]
    [InlineData("""{"name":"a","valid_hours":1.5}""")]
    [InlineData("""{"name":"a","valid_hours":"1"}""")]
    [InlineData("""{"name":"a","valid_hours":1,"extra":true}""")]
    [InlineData("[]")]
    public async Task A_body_outside_the_bounds_creates_nothing(string body)
    {
        await using var world = await HostedWorld.CreateAsync(fixture);

        using var response = await world.SendOperatorAsync(HttpMethod.Post, HostedWorld.Workers, world.Signed, body);

        await AssertRefusalAsync(response, HttpStatusCode.BadRequest, "request_invalid");
        (await world.ScalarAsync<long>(
            "select count(*) from public.hosted_worker where created_by = @op", ("op", world.OperatorId)))
            .ShouldBe(0L);
    }

    private static (HttpMethod Method, string Path, string? Body)[] Calls(Guid workerId) =>
    [
        (HttpMethod.Get, HostedWorld.Workers, null),
        (HttpMethod.Post, HostedWorld.Workers, HostedWorld.CreateBody("refused", 1)),
        (HttpMethod.Post, $"{HostedWorld.Workers}/{workerId:D}/revoke", null),
    ];

    private static JsonElement ItemOf(string page, Guid id)
    {
        using var document = JsonDocument.Parse(page);
        return document.RootElement.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == id)
            .Clone();
    }

    private static async Task AssertRefusalAsync(
        HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedCode)
    {
        var refusal = await AgentTestHarness.RefusalAsync(response, Token);
        refusal.Status.ShouldBe(expectedStatus, refusal.Body);
        refusal.Code.ShouldBe(expectedCode);
    }
}
