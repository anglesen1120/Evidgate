using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.MagicLink.Sql;

/// <summary>
/// <c>evidgate.magic_link_cleanup(integer)</c> on a private database so whole-table counts are exact: it
/// deletes only challenges whose <c>expires_at</c> and throttle windows whose <c>window_started_at</c> are
/// older than 24 hours by the database clock, honours the batch limit per table, and is executable by the
/// sweep role alone.
/// </summary>
[Trait("Category", "Docker")]
public sealed class MagicLinkCleanupTests : MagicLinkSqlTestBase
{
    public MagicLinkCleanupTests(DatabaseFixture fixture)
        : base(fixture, DatabaseIsolation.Dedicated)
    {
    }

    /// <summary>An old challenge and an old window go; a recently expired challenge, a live one and a fresh window stay.</summary>
    [Fact]
    public async Task Cleanup_Deletes_Only_Rows_Older_Than_24_Hours()
    {
        var user = await SeedUserAsync(NewAddress("cleanup"));
        var now = DateTimeOffset.UtcNow;
        var oldChallenge = await SeedChallengeAtAsync(
            user, FreshHash(), FreshHash(), now.AddHours(-26), now.AddHours(-26).AddMinutes(10));
        var recentExpired = await SeedChallengeAtAsync(
            user, FreshHash(), FreshHash(), now.AddHours(-24).AddMinutes(-10), now.AddHours(-24).AddMinutes(5));
        var live = await SeedLiveChallengeAsync(user, FreshHash(), FreshHash());
        var oldWindow = FreshHash();
        var freshWindow = FreshHash();
        await SeedThrottleAsync(oldWindow, now.AddHours(-25));
        await SeedThrottleAsync(freshWindow, now.AddHours(-23));

        var deleted = await WorkerScalarAsync<int>("select evidgate.magic_link_cleanup(1000)");

        deleted.ShouldBe(2, "one old challenge and one old throttle window");
        (await ChallengeExistsAsync(oldChallenge)).ShouldBeFalse();
        (await ChallengeExistsAsync(recentExpired)).ShouldBeTrue("expired 23h55m ago, inside the 24h window");
        (await ChallengeExistsAsync(live)).ShouldBeTrue();
        (await ThrottleExistsAsync(oldWindow)).ShouldBeFalse();
        (await ThrottleExistsAsync(freshWindow)).ShouldBeTrue("window started 23h ago, inside the 24h window");
        (await CountAsync("select count(*) from public.magic_link_challenge")).ShouldBe(2L);
        (await CountAsync("select count(*) from public.magic_link_throttle")).ShouldBe(1L);
        (await WorkerScalarAsync<int>("select evidgate.magic_link_cleanup(1000)")).ShouldBe(0);
    }

    /// <summary>The limit caps each table's batch: one call removes at most that many of each kind.</summary>
    [Fact]
    public async Task Cleanup_Honours_The_Batch_Limit()
    {
        var user = await SeedUserAsync(NewAddress("cleanup-limit"));
        var now = DateTimeOffset.UtcNow;
        await SeedChallengeAtAsync(
            user, FreshHash(), FreshHash(), now.AddHours(-26), now.AddHours(-26).AddMinutes(10));
        await SeedChallengeAtAsync(
            user, FreshHash(), FreshHash(), now.AddHours(-27), now.AddHours(-27).AddMinutes(10));
        await SeedThrottleAsync(FreshHash(), now.AddHours(-25));

        (await WorkerScalarAsync<int>("select evidgate.magic_link_cleanup(1)"))
            .ShouldBe(2, "at most one challenge and one window per call");
        (await CountAsync("select count(*) from public.magic_link_challenge")).ShouldBe(1L);
        (await CountAsync("select count(*) from public.magic_link_throttle")).ShouldBe(0L);

        (await WorkerScalarAsync<int>("select evidgate.magic_link_cleanup(1000)")).ShouldBe(1);
        (await CountAsync("select count(*) from public.magic_link_challenge")).ShouldBe(0L);
    }

    /// <summary>The app role is refused on a live call; only the sweep role holds EXECUTE and PUBLIC holds none.</summary>
    [Fact]
    public async Task Only_The_Sweep_Role_May_Execute_Cleanup()
    {
        var refusal = await AppRefusalAsync("select evidgate.magic_link_cleanup(10)");
        refusal.SqlState.ShouldBe(
            PostgresErrorCodes.InsufficientPrivilege, "evidgate_app must not run the magic-link cleanup");

        await using var connection = new NpgsqlConnection(Fixture.OwnerConnectionString);
        await connection.OpenAsync(Token);

        async Task<bool> CanExecuteAsync(string role)
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "select pg_catalog.has_function_privilege(@role, 'evidgate.magic_link_cleanup(integer)', 'EXECUTE')";
            command.Parameters.AddWithValue("role", role);
            return (bool)(await command.ExecuteScalarAsync(Token))!;
        }

        (await CanExecuteAsync("evidgate_app")).ShouldBeFalse();
        (await CanExecuteAsync("evidgate_operator")).ShouldBeFalse();
        (await CanExecuteAsync("evidgate_worker_sched")).ShouldBeTrue();

        await using var publicCommand = connection.CreateCommand();
        publicCommand.CommandText =
            """
            select count(*)
              from pg_catalog.pg_proc p
             where p.oid = 'evidgate.magic_link_cleanup(integer)'::regprocedure
               and (p.proacl is null
                    or exists (select 1 from pg_catalog.aclexplode(p.proacl) a where a.grantee = 0))
            """;
        ((long)(await publicCommand.ExecuteScalarAsync(Token))!).ShouldBe(0L, "PUBLIC must hold no EXECUTE");
    }

    private async Task<Guid> SeedChallengeAtAsync(
        Guid userId,
        byte[] tokenHmac,
        byte[] browserHmac,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        var id = Guid.CreateVersion7();
        await OwnerExecuteAsync(
            """
            insert into public.magic_link_challenge
                (id, user_id, token_hmac, browser_hmac, pepper_version, created_at, expires_at)
            values (@id, @user_id, @token_hmac, @browser_hmac, @pepper_version, @created_at, @expires_at)
            """,
            ("id", id),
            ("user_id", userId),
            ("token_hmac", tokenHmac),
            ("browser_hmac", browserHmac),
            ("pepper_version", PepperVersion),
            ("created_at", createdAt),
            ("expires_at", expiresAt));
        return id;
    }

    private Task<int> SeedThrottleAsync(byte[] emailHmac, DateTimeOffset windowStartedAt) =>
        OwnerExecuteAsync(
            "insert into public.magic_link_throttle (email_hmac, window_started_at, attempts) "
            + "values (@hmac, @started, 1)",
            ("hmac", emailHmac),
            ("started", windowStartedAt));

    private async Task<bool> ChallengeExistsAsync(Guid id) =>
        await CountAsync("select count(*) from public.magic_link_challenge where id = @value", ("value", id)) > 0;

    private async Task<bool> ThrottleExistsAsync(byte[] hmac) =>
        await CountAsync("select count(*) from public.magic_link_throttle where email_hmac = @value", ("value", hmac)) > 0;

    private Task<long> CountAsync(string sql, params (string Name, object Value)[] values) =>
        OwnerScalarAsync<long>(sql, values);
}
