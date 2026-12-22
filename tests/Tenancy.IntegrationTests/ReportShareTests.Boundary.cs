using System.Net;
using System.Net.Http.Headers;
using Shouldly;
using Xunit;
using static Tenancy.IntegrationTests.RegistryApi;
using static Tenancy.IntegrationTests.ReportTestWorld;

namespace Tenancy.IntegrationTests;

/// <summary>What a bad, foreign or spent token and a signed-in reader can and cannot get out of a share link.</summary>
public sealed partial class ReportShareTests
{
    [Fact]
    public async Task Share_BadTokens_GiveIdenticalNotFound_WithShareHeadersOnEveryAnswer()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var shareId = issued.Id("share_id");
        var revokedToken = (await IssueAsync(world, seed.Report)).Text("token")!;
        var revokedId = await Scalar<Guid>(
            world,
            $"select id from public.test_report_share where org_id = '{world.Org:D}' and revoked_at is null and id <> '{shareId:D}'");
        (await world.Client.SendAsync(HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{revokedId:D}", Caller(world)))
            .Status.ShouldBe(HttpStatusCode.NoContent);

        var control = await ReadSharedAsync(world.Client, token);
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);

        var expiredToken = await SeedExpiredAsync(world, seed.Report, token, "ExpiredPfx01", "now() - interval '1 day'");

        var bad = new List<ApiAnswer>
        {
            await ReadSharedAsync(world.Client, null),
            await ReadSharedAsync(world.Client, "not-a-token"),
            await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43)),
            await ReadSharedAsync(world.Client, revokedToken),
            await ReadSharedAsync(world.Client, expiredToken),
        };

        foreach (var answer in bad)
        {
            answer.Status.ShouldBe(HttpStatusCode.NotFound);
            answer.Body.GetRawText().ShouldBe(bad[0].Body.GetRawText());
            answer.Headers.GetValues("Cache-Control").ShouldContain("no-store");
            answer.Headers.GetValues("X-Robots-Tag").ShouldContain("noindex");
            answer.Headers.GetValues("Referrer-Policy").ShouldContain("no-referrer");
            answer.Headers.Contains("Set-Cookie").ShouldBeFalse();
        }
    }

    [Fact]
    public async Task Share_TokenReadsOnlyItsReport_AndIsRefusedAsBearerAndFromPrivateRoutes()
    {
        await using var world = await StartWorldAsync(fixture);
        var first = await SeedReportAsync(world);
        var second = await SeedReportAsync(world);
        var issued = await IssueAsync(world, first.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;

        var own = await ReadSharedAsync(world.Client, token);
        own.Status.ShouldBe(HttpStatusCode.OK, own.ErrorMessage);
        own.Body.GetProperty("payload").GetProperty("sections")[0].GetProperty("data")
            .GetProperty("nodes").EnumerateArray().Select(n => n.GetGuid()).ShouldContain(first.Node);
        own.Body.GetProperty("payload").GetProperty("sections")[0].GetProperty("data")
            .GetProperty("nodes").EnumerateArray().Select(n => n.GetGuid()).ShouldNotContain(second.Node);

        // The token is no credential on a private route, whether sent as a bearer or in its own header.
        foreach (var path in new[]
                 {
                     ReportPath(world.Project),
                     ReportPath(world.Project, $"/{first.Report:D}"),
                     ReportPath(world.Project, $"/{second.Report:D}"),
                     ReportPath(world.Project, $"/{first.Report:D}/download?format=xlsx"),
                     SharePath(world.Project, first.Report),
                 })
        {
            var asBearer = await world.Client.SendAsync(
                HttpMethod.Get, path, headers => headers.Authorization = new AuthenticationHeaderValue("Bearer", token));
            asBearer.Status.ShouldBe(HttpStatusCode.Unauthorized, path);
            var asHeader = await world.Client.SendAsync(
                HttpMethod.Get, path, headers => headers.TryAddWithoutValidation(ShareHeader, token));
            asHeader.Status.ShouldBe(HttpStatusCode.Unauthorized, path);
        }
    }

    [Fact]
    public async Task Share_LiveBrowserSession_ChangesNothing_BeforeAndAfterRevoke()
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;

        await CookieSessionHost.SeedTenantAsync(fixture, world.Database);
        await using var host = CookieSessionHost.Start(
            fixture.AppConnectionString(world.Database), TenancyApiFactory.Keys.Configuration);
        using var browser = host.CreateSessionClient();
        var cookie = (await host.SignInAsync(browser)).Both();
        Action<HttpRequestHeaders> signedIn = headers => headers.TryAddWithoutValidation("Cookie", cookie);

        // Positive control: the cookie is a live session on this host.
        (await browser.SendAsync(HttpMethod.Get, "/v1/me", signedIn)).Status.ShouldBe(HttpStatusCode.OK);

        var anonymous = await ReadSharedAsync(browser, token);
        var withSession = await ReadSharedAsync(browser, token, signedIn);
        withSession.Status.ShouldBe(HttpStatusCode.OK, withSession.ErrorMessage);
        withSession.Body.GetRawText().ShouldBe(anonymous.Body.GetRawText());
        withSession.Headers.Contains("Set-Cookie").ShouldBeFalse();

        var shareId = issued.Id("share_id");
        (await world.Client.SendAsync(HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{shareId:D}", Caller(world)))
            .Status.ShouldBe(HttpStatusCode.NoContent);

        var revoked = await ReadSharedAsync(browser, token, signedIn);
        revoked.Status.ShouldBe(HttpStatusCode.NotFound);
        revoked.Headers.Contains("Set-Cookie").ShouldBeFalse();
    }

    [Theory]
    [InlineData("project")]
    [InlineData("organization")]
    public async Task Share_DeletedOwner_GivesTheSame404AsAnUnknownToken(string owner)
    {
        await using var world = await StartWorldAsync(fixture);
        var seed = await SeedReportAsync(world);
        var issued = await IssueAsync(world, seed.Report);
        issued.Status.ShouldBe(HttpStatusCode.Created, issued.ErrorMessage);
        var token = issued.Text("token")!;
        var control = await ReadSharedAsync(world.Client, token);
        control.Status.ShouldBe(HttpStatusCode.OK, control.ErrorMessage);

        var id = owner == "project" ? world.Project : world.Org;
        await fixture.ExecuteAsync(world.Database, $"update public.{owner} set status = 'deleted' where id = '{id:D}'");

        var gone = await ReadSharedAsync(world.Client, token);
        var unknown = await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43));
        gone.Status.ShouldBe(HttpStatusCode.NotFound);
        gone.Body.GetRawText().ShouldBe(unknown.Body.GetRawText());
    }

    [Fact]
    public async Task Share_OverBudget_AllTokensGetTheSame429_KeyedByClientAddressNotToken()
    {
        var configuration = new Dictionary<string, string?>(TenancyApiFactory.Keys.Configuration, StringComparer.Ordinal)
        {
            ["EVIDGATE:Identity:RateLimits:ReportShareLimit"] = "2",
            ["EVIDGATE:Identity:RateLimits:ReportShareWindowSeconds"] = "60",
        };
        await using var world = await StartWorldAsync(fixture, configuration);
        var seed = await SeedReportAsync(world);

        var active = await IssueAsync(world, seed.Report);
        active.Status.ShouldBe(HttpStatusCode.Created, active.ErrorMessage);
        var activeToken = active.Text("token")!;
        var revoked = await IssueAsync(world, seed.Report);
        revoked.Status.ShouldBe(HttpStatusCode.Created, revoked.ErrorMessage);
        var revokedToken = revoked.Text("token")!;
        var revokedId = revoked.Id("share_id");
        (await world.Client.SendAsync(
            HttpMethod.Delete, SharePath(world.Project, seed.Report) + $"/{revokedId:D}", Caller(world)))
            .Status.ShouldBe(HttpStatusCode.NoContent);

        // The window lives in the shared database, so earlier tests of this class have already counted into it.
        await fixture.ExecuteAsync(world.Database, "delete from public.rate_limit_window where surface = 'report_share'");

        // Two units of the budget: one good token and one unknown token both spend from the same address bucket.
        var first = await ReadSharedAsync(world.Client, activeToken);
        first.Status.ShouldBe(HttpStatusCode.OK, first.ErrorMessage);
        var second = await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43));
        second.Status.ShouldBe(HttpStatusCode.NotFound);

        var limited = new List<ApiAnswer>
        {
            await ReadSharedAsync(world.Client, activeToken),
            await ReadSharedAsync(world.Client, "evg_share_UnknownPfx1_" + new string('A', 43)),
            await ReadSharedAsync(world.Client, revokedToken),
            await ReadSharedAsync(world.Client, "not-a-token"),
        };

        foreach (var answer in limited)
        {
            answer.Status.ShouldBe(HttpStatusCode.TooManyRequests);
            answer.ErrorCode.ShouldBe("rate_limited");
            answer.Body.GetRawText().ShouldBe(limited[0].Body.GetRawText());
            answer.Headers.GetValues("Cache-Control").ShouldContain("no-store");
            answer.Headers.GetValues("X-Robots-Tag").ShouldContain("noindex");
            answer.Headers.GetValues("Referrer-Policy").ShouldContain("no-referrer");
            answer.Headers.Contains("Set-Cookie").ShouldBeFalse();
            answer.Headers.RetryAfter.ShouldNotBeNull();
        }
    }
}
