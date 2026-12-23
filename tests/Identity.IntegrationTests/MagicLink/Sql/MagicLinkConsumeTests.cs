using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// <c>evidgate_resolve.magic_link_consume(bytea, bytea)</c> on real PostgreSQL: one conditional update decides
/// the single winner under parallel calls, a wrong browser increments the attempt counter without ever consuming
/// and the fifth attempt leaves the challenge dead, an expired or replayed token is indistinguishable from an
/// unknown one, and a disabled account is refused with its own outcome.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkConsumeTests : MagicLinkSqlTestBase
{
    public MagicLinkConsumeTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>Two parallel calls with the right browser never both succeed: one is <c>ok</c>, one <c>gone</c>.</summary>
    [Fact]
    public async Task Parallel_Consume_Has_One_Winner()
    {
        var (user, _) = await SeedActiveMemberAsync();
        var token = FreshHash();
        var browser = FreshHash();
        var challenge = await SeedLiveChallengeAsync(user, token, browser);

        var first = ConsumeAsync(token, browser);
        var second = ConsumeAsync(token, browser);
        var results = await Task.WhenAll(first, second);

        results.Select(result => result.Outcome).OrderBy(outcome => outcome, StringComparer.Ordinal).ToArray()
            .ShouldBe(["gone", "ok"]);
        results.Count(result => result.Outcome == "ok" && result.UserId == user)
            .ShouldBe(1, "the winning call names the user");
        results.Where(result => result.Outcome == "gone").ShouldAllBe(result => result.UserId == null);

        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where id = @id and consumed_at is not null",
            ("id", challenge)))
            .ShouldBe(1, "the one winner consumed the challenge");
    }

    /// <summary>
    /// A wrong browser increments <c>failed_attempts</c> and never consumes; the fifth attempt leaves the
    /// challenge dead so the right browser also gets <c>gone</c> instead of <c>ok</c>.
    /// </summary>
    [Fact]
    public async Task Wrong_Browser_Increments_Never_Consumes_And_Fifth_Kills()
    {
        var (user, _) = await SeedActiveMemberAsync();
        var token = FreshHash();
        var browser = FreshHash();
        var wrong = FreshHash();
        var challenge = await SeedLiveChallengeAsync(user, token, browser);

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            var result = await ConsumeAsync(token, wrong);

            result.Outcome.ShouldBe("wrong_browser", $"wrong browser attempt {attempt}");
            result.UserId.ShouldBeNull();
            (await OwnerScalarAsync<long>(
                "select failed_attempts::bigint from public.magic_link_challenge where id = @id",
                ("id", challenge)))
                .ShouldBe(attempt);
            (await OwnerScalarAsync<long>(
                "select count(*) from public.magic_link_challenge where id = @id and consumed_at is null",
                ("id", challenge)))
                .ShouldBe(1, "a wrong browser never consumes the challenge");
        }

        (await ConsumeAsync(token, wrong)).Outcome.ShouldBe("gone", "a sixth wrong attempt finds the challenge dead");
        (await ConsumeAsync(token, browser)).Outcome.ShouldBe("gone", "the fifth wrong attempt killed the challenge");
        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where id = @id and consumed_at is null",
            ("id", challenge)))
            .ShouldBe(1);
    }

    /// <summary>Wrong attempts below the threshold leave the challenge for the right browser; replay is gone.</summary>
    [Fact]
    public async Task Wrong_Browser_Below_Threshold_Leaves_The_Challenge_Consumable_Once()
    {
        var (user, _) = await SeedActiveMemberAsync();
        var token = FreshHash();
        var browser = FreshHash();
        var challenge = await SeedLiveChallengeAsync(user, token, browser);

        (await ConsumeAsync(token, FreshHash())).Outcome.ShouldBe("wrong_browser");
        (await ConsumeAsync(token, FreshHash())).Outcome.ShouldBe("wrong_browser");

        var ok = await ConsumeAsync(token, browser);
        ok.Outcome.ShouldBe("ok");
        ok.UserId.ShouldBe(user);

        var replay = await ConsumeAsync(token, browser);
        replay.Outcome.ShouldBe("gone", "a replayed token is indistinguishable from an unknown one");
        replay.UserId.ShouldBeNull();
        (await ConsumeAsync(FreshHash(), browser)).Outcome.ShouldBe("gone", "an unknown token is gone");

        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where id = @id and consumed_at is not null",
            ("id", challenge)))
            .ShouldBe(1);
    }

    /// <summary>An expired challenge is gone for the right browser and never increments for a wrong one.</summary>
    [Fact]
    public async Task Expired_Challenge_Is_Gone_For_Right_And_Wrong_Browser()
    {
        var (user, _) = await SeedActiveMemberAsync();
        var token = FreshHash();
        var browser = FreshHash();
        var challenge = await SeedExpiredChallengeAsync(user, token, browser);

        (await ConsumeAsync(token, browser)).Outcome.ShouldBe("gone");
        (await ConsumeAsync(token, FreshHash())).Outcome.ShouldBe("gone");

        (await OwnerScalarAsync<long>(
            "select failed_attempts::bigint from public.magic_link_challenge where id = @id",
            ("id", challenge)))
            .ShouldBe(0, "an expired challenge does not count wrong-browser attempts");
        (await OwnerScalarAsync<long>(
            "select count(*) from public.magic_link_challenge where id = @id and consumed_at is null",
            ("id", challenge)))
            .ShouldBe(1);
    }

    /// <summary>A disabled account is refused after the challenge is consumed, with <c>account_disabled</c>.</summary>
    [Fact]
    public async Task Disabled_User_Consume_Returns_Account_Disabled()
    {
        var (user, _) = await SeedActiveMemberAsync(userStatus: "disabled");
        var token = FreshHash();
        var browser = FreshHash();
        await SeedLiveChallengeAsync(user, token, browser);

        (await ConsumeAsync(token, browser)).Outcome.ShouldBe("account_disabled");
        (await ConsumeAsync(token, browser)).Outcome.ShouldBe("gone", "a consumed token cannot be tried again");
    }
}
