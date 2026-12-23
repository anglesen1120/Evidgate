using System.Net;
using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Http;

/// <summary>
/// Case, whitespace and compatibility variants of one address share its throttle, known or not, and two parallel
/// requests at the last slot admit exactly one link while both still answer 202.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkHttpVariantThrottleTests(DatabaseFixture fixture) : MagicLinkHttpTestBase(fixture)
{
    [Fact]
    public async Task Case_Whitespace_And_Compatibility_Variants_Share_One_Address_Throttle()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("variant");
        var (user, _) = await SeedActiveMemberAsync(address);

        var fullwidth = string.Concat(address.Select(character =>
            character is >= '!' and <= '~' ? (char)(character + 0xFEE0) : character));
        var variants = new[] { address.ToUpperInvariant(), "  " + address + "  ", fullwidth, address };

        for (var attempt = 0; attempt < 3; attempt++)
        {
            mail.Clear();
            using var response = await RequestAsync(client, variants[attempt]);
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, $"variant {attempt}");
            mail.Messages.Count.ShouldBe(1, $"variant {attempt} must be inside the throttle");
            mail.Messages[0].Recipient.ShouldBe(address, "the variant normalises onto the stored address");
        }

        mail.Clear();
        using (var fourth = await RequestAsync(client, variants[3]))
        {
            fourth.StatusCode.ShouldBe(HttpStatusCode.Accepted, "the fourth variant is throttled silently");
            AssertMagicCookieShape(fourth);
        }

        mail.Messages.ShouldBeEmpty("the fourth normalised variant sends no fourth mail");
        (await OwnerScalarAsync("select count(*) from public.magic_link_throttle"))
            .ShouldBe(1L, "all variants share one throttle key");
        (await OwnerScalarAsync("select attempts::bigint from public.magic_link_throttle"))
            .ShouldBe(4L, "the count is clamped at limit + 1");
        (await OwnerScalarAsync(
            "select count(*) from public.magic_link_challenge where user_id = @user",
            [("user", user)])).ShouldBe(3L);
    }

    [Fact]
    public async Task Unknown_Address_Variants_Share_One_Throttle_Key_And_Send_Nothing()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var client = host.CreateClient();
        var address = NewAddress("unknown-variant");
        var fullwidth = string.Concat(address.Select(character =>
            character is >= '!' and <= '~' ? (char)(character + 0xFEE0) : character));
        var variants = new[] { address.ToUpperInvariant(), fullwidth, "  " + address + "  ", address };

        foreach (var variant in variants)
        {
            using var response = await RequestAsync(client, variant);
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
            AssertMagicCookieShape(response);
        }

        mail.Messages.ShouldBeEmpty("an unknown address never receives mail");
        (await OwnerScalarAsync("select count(*) from public.magic_link_throttle"))
            .ShouldBe(1L, "all unknown variants share one throttle key");
        (await OwnerScalarAsync("select attempts::bigint from public.magic_link_throttle"))
            .ShouldBe(4L, "the unknown address is counted and clamped too");
        (await OwnerScalarAsync("select count(*) from public.magic_link_challenge")).ShouldBe(0L);
        (await OwnerScalarAsync("select count(*) from public.audit_log where action = 'auth.magic_link_requested'")).ShouldBe(0L);
    }

    [Fact]
    public async Task Two_Parallel_Requests_At_The_Throttle_Boundary_Admit_Only_One()
    {
        var mail = new CapturingMagicLinkMail();
        using var host = MagicLinkHttpHost.Start(Fixture, mail: mail);
        using var first = host.CreateClient();
        using var second = host.CreateClient();
        var address = NewAddress("parallel-boundary");
        var (user, _) = await SeedActiveMemberAsync(address);

        for (var prior = 0; prior < 2; prior++)
        {
            using var accepted = await RequestAsync(first, address);
            accepted.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }

        mail.Clear();
        var parallel = await Task.WhenAll(RequestAsync(first, address), RequestAsync(second, address));
        foreach (var response in parallel)
        {
            response.StatusCode.ShouldBe(HttpStatusCode.Accepted, "the boundary loser is still a silent 202");
            AssertMagicCookieShape(response);
            response.Dispose();
        }

        mail.Messages.Count.ShouldBe(1, "only one of the two parallel requests fits the third slot");
        (await OwnerScalarAsync(
            "select count(*) from public.magic_link_challenge where user_id = @user",
            [("user", user)])).ShouldBe(3L);
        (await OwnerScalarAsync("select count(*) from public.magic_link_throttle")).ShouldBe(1L);
        (await OwnerScalarAsync("select attempts::bigint from public.magic_link_throttle"))
            .ShouldBe(4L, "both parallel attempts are counted and clamped");
    }
}
