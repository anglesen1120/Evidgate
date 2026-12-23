using System.Net;
using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// What one browser keeps across repeated requests and refusals, what a busy audit chain answers on each route,
/// and JSON text the parser accepts but cannot hand back as a string.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpBrowserTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task A_Repeat_Keeps_The_Browser_Secret_So_Every_Delivered_Link_Still_Opens()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("resend");
        await SeedActiveMemberAsync(address);

        var (first, cookie) = await RequestLinkAsync(client, mail, address);
        var (second, secondCookie) = await RequestLinkAsync(client, mail, address, cookie);
        secondCookie.ShouldBe(cookie);
        second.ShouldNotBe(first);
        var (third, _) = await RequestLinkAsync(client, mail, address, cookie);

        mail.Clear();
        using (var throttled = await RequestAsync(client, address, cookie))
        {
            throttled.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            MagicCookieValue(throttled).ShouldBe(cookie, "a throttled resend stores nothing and must keep the secret");
            AssertMagicCookieShape(throttled);
        }

        mail.Messages.ShouldBeEmpty();
        using var newest = await VerifyAsync(client, third, cookie);
        newest.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        using var oldest = await VerifyAsync(client, first, cookie);
        oldest.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_Malformed_Cookie_Is_Replaced_And_A_Fourth_Live_Link_Retires_The_Oldest()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("malformed-cookie");
        await SeedActiveMemberAsync(address);

        var (first, cookie) = await RequestLinkAsync(client, mail, address, "not-a-secret");
        cookie.ShouldNotBe("not-a-secret");
        cookie.Length.ShouldBe(43);
        await RequestLinkAsync(client, mail, address, cookie);
        await RequestLinkAsync(client, mail, address, cookie);
        await OwnerExecuteAsync("delete from public.magic_link_throttle", []);
        var (fourth, _) = await RequestLinkAsync(client, mail, address, cookie);

        using var retired = await VerifyAsync(client, first, cookie);
        AssertVerifyRefused(retired, HttpStatusCode.Unauthorized);
        using var live = await VerifyAsync(client, fourth, cookie);
        live.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_Link_From_Another_Browser_Is_Refused_Without_Costing_This_Browser_Its_Own()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("two-browsers");
        await SeedActiveMemberAsync(address);

        var (elsewhere, _) = await RequestLinkAsync(client, mail, address);
        var (here, cookie) = await RequestLinkAsync(client, mail, address);

        using var refused = await VerifyAsync(client, elsewhere, cookie);
        AssertVerifyRefused(refused, HttpStatusCode.Unauthorized);
        using var accepted = await VerifyAsync(client, here, cookie);
        accepted.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_Busy_Audit_Chain_Answers_202_Without_A_Link_And_A_Spent_Link_Answers_401()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("busy-chain");
        var (userId, orgId) = await SeedActiveMemberAsync(address);
        var (token, cookie) = await RequestLinkAsync(client, mail, address);

        await using var holder = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await holder.OpenAsync(Token);
        await using var transaction = await holder.BeginTransactionAsync(Token);
        await using (var hold = holder.CreateCommand())
        {
            hold.CommandText = "select pg_advisory_xact_lock(hashtext('audit:' || @org::text))";
            hold.Parameters.AddWithValue("org", orgId);
            await hold.ExecuteNonQueryAsync(Token);
        }

        mail.Clear();
        using var requested = await RequestAsync(client, address, cookie);
        requested.StatusCode.ShouldBe(HttpStatusCode.Accepted, "a busy chain must not mark an eligible address");
        mail.Messages.ShouldBeEmpty();
        (await OwnerScalarAsync("select count(*) from public.magic_link_challenge")).ShouldBe(1);

        using var verified = await VerifyAsync(client, token, cookie);
        AssertVerifyRefused(verified, HttpStatusCode.Unauthorized);
        (await ErrorCodeAsync(verified)).ShouldBe("token_invalid");
        (await SessionCountAsync(userId)).ShouldBe(0);
        await transaction.RollbackAsync(Token);

        // A parallel request that cannot even reach the address's throttle row answers the same way.
        await using var rowHold = await holder.BeginTransactionAsync(Token);
        await using (var lockRow = holder.CreateCommand())
        {
            lockRow.CommandText = "select 1 from public.magic_link_throttle for update";
            await lockRow.ExecuteNonQueryAsync(Token);
        }

        using var queued = await RequestAsync(client, address, cookie);
        queued.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        mail.Messages.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_Foreign_Page_Cannot_Use_Up_The_Per_Ip_Budget()
    {
        using var host = MagicLinkHttpHost.Start(
            Fixture, mail: new CapturingMagicLinkMail(), requestLimit: 1, verifyLimit: 1);
        using var client = host.CreateClient();

        foreach (var (path, json) in new[] { (RequestPath, """{"email":"a@example.test"}"""), (VerifyPath, """{"token":"x"}""") })
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                using var foreign = await PostJsonAsync(client, path, json, origin: "https://evil.example");
                foreign.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
            }

            using var own = await PostJsonAsync(client, path, json);
            own.StatusCode.ShouldNotBe(HttpStatusCode.TooManyRequests, path);
        }
    }

    [Fact]
    public async Task A_Browser_On_A_Host_Without_The_Public_Base_Url_Is_Told_503_Not_403()
    {
        using var host = MagicLinkHttpHost.Start(
            Fixture, mail: new CapturingMagicLinkMail(), withPublicBaseUrl: false);
        using var client = host.CreateClient();

        using var response = await PostJsonAsync(
            client, RequestPath, """{"email":"a@example.test"}""", origin: PublicBaseUrl);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).ShouldBe("unavailable");
    }

    [Theory]
    [InlineData(RequestPath, """{"email":"a\ud800@example.test"}""")]
    [InlineData(RequestPath, """{"\ud800":1,"email":"a@example.test"}""")]
    [InlineData(RequestPath, """{"email":"a\ufffe@example.test"}""")]
    [InlineData(VerifyPath, """{"token":"\udc00"}""")]
    [InlineData("/v1/auth/invite-token", """{"invite_token":"\ud800"}""")]
    public async Task Text_That_Is_Not_Valid_Unicode_Is_422_Never_500(string path, string json)
    {
        using var host = MagicLinkHttpHost.Start(Fixture, mail: new CapturingMagicLinkMail());
        using var client = host.CreateClient();

        using var response = await PostJsonAsync(client, path, json);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeAsync(response)).ShouldBe("request_invalid");
    }
}
