using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// The issue definer keeps at most three live challenges per user: a fourth issue consumes the oldest
/// unconsumed live challenge and leaves the newest three, so a burst of requests cannot leave an unbounded set
/// of usable links behind. The rows are not deleted until the cleanup sweep, so the eviction marks them consumed.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkRetentionTests : MagicLinkSqlTestBase
{
    public MagicLinkRetentionTests(DatabaseFixture fixture)
        : base(fixture)
    {
    }

    /// <summary>Three issues leave three live challenges; a fourth marks the oldest consumed and keeps three.</summary>
    [Fact]
    public async Task Fourth_Issue_Consumes_The_Oldest_And_Keeps_The_Newest_Three()
    {
        var email = NewAddress("retain");
        var (user, _) = await SeedActiveMemberAsync(email);
        var emailHmac = Hash("throttle:" + email);

        for (var index = 1; index <= 3; index++)
        {
            var issued = await IssueAsync(email, emailHmac: emailHmac, limit: 10);
            issued.Outcome.ShouldBe("issued", $"issue {index}");
        }

        (await ChallengeCountAsync(user, "consumed_at is not null")).ShouldBe(0, "three live challenges fit the cap");
        (await ChallengeCountAsync(user, "consumed_at is null")).ShouldBe(3);

        var fourth = await IssueAsync(email, emailHmac: emailHmac, limit: 10);
        fourth.Outcome.ShouldBe("issued", "the fourth issue evicts the oldest challenge and inserts its own");

        (await ChallengeCountAsync(user, "consumed_at is not null")).ShouldBe(1, "exactly the oldest live challenge");
        (await ChallengeCountAsync(user, "consumed_at is null")).ShouldBe(3, "three live challenges remain at any time");
        (await ChallengeCountAsync(user, "true")).ShouldBe(4, "the evicted row stays for cleanup");

        var oldestConsumed = await OwnerScalarAsync<long>(
            """
            select count(*)
              from public.magic_link_challenge c
             where c.user_id = @user
               and c.consumed_at is not null
               and c.id = (
                     select newest.id
                       from public.magic_link_challenge newest
                      where newest.user_id = @user
                      order by newest.created_at, newest.id
                      limit 1)
            """,
            ("user", user));
        oldestConsumed.ShouldBe(1, "the consumed row is the oldest challenge");

        (await OwnerScalarAsync<long>(
            """
            select count(*)
              from public.magic_link_challenge c
             where c.user_id = @user
               and c.consumed_at is null
               and c.id in (
                     select newest.id
                       from public.magic_link_challenge newest
                      where newest.user_id = @user
                        and newest.consumed_at is null
                      order by newest.created_at desc, newest.id desc
                      limit 3)
            """,
            ("user", user)))
            .ShouldBe(3, "the three newest challenges stay live");
    }

    private Task<long> ChallengeCountAsync(Guid userId, string predicate) =>
        OwnerScalarAsync<long>(
            $"select count(*) from public.magic_link_challenge where user_id = @user and {predicate}",
            ("user", userId));
}
