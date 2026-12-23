using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// The per-address throttle of <c>evidgate_resolve.magic_link_issue</c> on real PostgreSQL: the limit holds for
/// a known address and an unknown one alike, the window resets by the database clock, two parallel issues for
/// one address serialize on the address row, and the stored count is clamped at <c>limit + 1</c>.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkThrottleTests : MagicLinkSqlTestBase
{
    public MagicLinkThrottleTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>Requests up to the limit are issued; the next is throttled with no recipient, and the count is clamped.</summary>
    [Fact]
    public async Task Fourth_Request_Within_Window_Is_Throttled_With_No_Recipient()
    {
        var email = NewAddress("throttle");
        var (user, _) = await SeedActiveMemberAsync(email);
        var emailHmac = Hash("throttle:" + email);

        for (var index = 1; index <= DefaultLimit; index++)
        {
            var issued = await IssueAsync(email, emailHmac: emailHmac);
            issued.Outcome.ShouldBe("issued", $"request {index} is inside the limit");
            issued.Recipient.ShouldBe(email);
            issued.Locale.ShouldBe("en");
        }

        var throttled = await IssueAsync(email, emailHmac: emailHmac);
        throttled.Outcome.ShouldBe("throttled");
        throttled.Recipient.ShouldBeNull("a throttled request carries no recipient");
        throttled.Locale.ShouldBeNull("a throttled request carries no locale");

        var again = await IssueAsync(email, emailHmac: emailHmac);
        again.Outcome.ShouldBe("throttled");

        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where user_id = @user",
            ("user", user)))
            .ShouldBe(DefaultLimit, "a throttled request inserts no challenge");
        (await OwnerScalarAsync<long>(
            "select attempts::bigint from public.magic_link_throttle where email_hmac = @hmac",
            ("hmac", emailHmac)))
            .ShouldBe(DefaultLimit + 1L, "the stored attempt count is clamped at limit + 1");
    }

    /// <summary>An unknown address is throttled at the same limit after the same statements, with no recipient.</summary>
    [Fact]
    public async Task Unknown_Address_Is_Throttled_After_The_Limit()
    {
        const int limit = 2;
        var email = NewAddress("unknown");
        var emailHmac = Hash("throttle:" + email);

        var first = await IssueAsync(email, emailHmac: emailHmac, limit: limit);
        var second = await IssueAsync(email, emailHmac: emailHmac, limit: limit);
        first.Outcome.ShouldBe("ineligible", "an unknown address is never issued");
        first.Recipient.ShouldBeNull();
        second.Outcome.ShouldBe("ineligible");

        var third = await IssueAsync(email, emailHmac: emailHmac, limit: limit);
        third.Outcome.ShouldBe("throttled", "the throttle counts unknown addresses as well");
        third.Recipient.ShouldBeNull();

        (await OwnerScalarAsync<long>(
            "select attempts::bigint from public.magic_link_throttle where email_hmac = @hmac",
            ("hmac", emailHmac)))
            .ShouldBe(limit + 1L);
    }

    /// <summary>Moving the window back past its length as the owner resets the count and admits again.</summary>
    [Fact]
    public async Task Window_Reset_Admits_Again()
    {
        const int limit = 2;
        var email = NewAddress("window");
        var (user, _) = await SeedActiveMemberAsync(email);
        var emailHmac = Hash("throttle:" + email);

        (await IssueAsync(email, emailHmac: emailHmac, limit: limit)).Outcome.ShouldBe("issued");
        (await IssueAsync(email, emailHmac: emailHmac, limit: limit)).Outcome.ShouldBe("issued");
        (await IssueAsync(email, emailHmac: emailHmac, limit: limit)).Outcome.ShouldBe("throttled");

        await OwnerExecuteAsync(
            """
            update public.magic_link_throttle
               set window_started_at = window_started_at - interval '901 seconds'
             where email_hmac = @hmac
            """,
            ("hmac", emailHmac));

        var afterReset = await IssueAsync(email, emailHmac: emailHmac, limit: limit);
        afterReset.Outcome.ShouldBe("issued", "a window older than its length starts a new one");
        afterReset.Recipient.ShouldBe(email);

        (await OwnerScalarAsync<long>(
            "select attempts::bigint from public.magic_link_throttle where email_hmac = @hmac",
            ("hmac", emailHmac)))
            .ShouldBe(1L, "the new window starts again at one attempt");
        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where user_id = @user",
            ("user", user)))
            .ShouldBe(3L);
    }

    /// <summary>Two parallel issues for one address serialize on the throttle row: one wins the single slot.</summary>
    [Fact]
    public async Task Parallel_Issues_Serialise_On_The_Address_Row()
    {
        var email = NewAddress("parallel");
        var (user, _) = await SeedActiveMemberAsync(email);
        var emailHmac = Hash("throttle:" + email);

        var results = await Task.WhenAll(
            IssueAsync(email, emailHmac: emailHmac, limit: 1),
            IssueAsync(email, emailHmac: emailHmac, limit: 1));

        results.Select(result => result.Outcome).OrderBy(outcome => outcome, StringComparer.Ordinal).ToArray()
            .ShouldBe(["issued", "throttled"]);

        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where user_id = @user",
            ("user", user)))
            .ShouldBe(1L, "only the admitted request inserted a challenge");
        (await OwnerScalarAsync<long>(
            "select attempts::bigint from public.magic_link_throttle where email_hmac = @hmac",
            ("hmac", emailHmac)))
            .ShouldBe(2L, "the losing request was counted too");
    }
}
