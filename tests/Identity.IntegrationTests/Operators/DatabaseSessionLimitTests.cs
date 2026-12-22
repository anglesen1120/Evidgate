using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// The idle and absolute session limits at the exact boundary instant. Every case runs in one
/// transaction, where <c>now()</c> is frozen, so a deadline at <c>now()</c> is refused and one at
/// <c>now() + 1µs</c> is accepted without a clock race; a sliding idle end never moves the absolute end.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseSessionLimitTests(DatabaseFixture fixture) : DatabaseOperatorAuthTestBase(fixture)
{
    [Fact]
    public async Task Use_Refuses_Idle_Deadline_AtNow_And_Accepts_One_Microsecond_Later()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();

        var atDeadline = TokenHash();
        var beforeDeadline = TokenHash();
        await using (var transaction = await owner.BeginTransactionAsync(Token))
        {
            await InsertAsync(owner, transaction, operatorId, atDeadline, "now()", "now() + interval '8 hours'");
            await InsertAsync(
                owner,
                transaction,
                operatorId,
                beforeDeadline,
                "now() + interval '1 microsecond'",
                "now() + interval '8 hours'");

            (await UseSessionAsync(owner, atDeadline, transaction))
                .ShouldBeNull("an idle deadline equal to now() is already expired (now() < idle_expires_at)");
            var accepted = await UseSessionAsync(owner, beforeDeadline, transaction);
            accepted.ShouldNotBeNull("one microsecond past now() is still live");
            accepted.OperatorId.ShouldBe(operatorId);
            await transaction.RollbackAsync(Token);
        }
    }

    [Fact]
    public async Task Use_Refuses_Absolute_Deadline_AtNow_And_Accepts_One_Microsecond_Later()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();

        var atDeadline = TokenHash();
        var beforeDeadline = TokenHash();
        await using (var transaction = await owner.BeginTransactionAsync(Token))
        {
            await InsertAsync(owner, transaction, operatorId, atDeadline, "now()", "now()");
            await InsertAsync(
                owner,
                transaction,
                operatorId,
                beforeDeadline,
                "now() + interval '1 microsecond'",
                "now() + interval '1 microsecond'");

            (await UseSessionAsync(owner, atDeadline, transaction))
                .ShouldBeNull("an absolute deadline equal to now() ends the session");
            var accepted = await UseSessionAsync(owner, beforeDeadline, transaction);
            accepted.ShouldNotBeNull("one microsecond before the absolute end is still live");
            accepted.OperatorId.ShouldBe(operatorId);
            await transaction.RollbackAsync(Token);
        }
    }

    [Fact]
    public async Task Use_Slides_Idle_But_Never_Extends_Absolute()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        var hash = TokenHash();
        await using var owner = await OpenOwnerAsync();

        await using (var transaction = await owner.BeginTransactionAsync(Token))
        {
            await InsertAsync(
                owner,
                transaction,
                operatorId,
                hash,
                "now() + interval '1 minute'",
                "now() + interval '10 minutes'");

            var used = await UseSessionAsync(owner, hash, transaction);
            used.ShouldNotBeNull();
            used.IdleExpiresAt.ShouldBe(used.AbsoluteExpiresAt, "idle is capped at the absolute end");
            used.IdleExpiresAt.ShouldBeLessThanOrEqualTo(used.AbsoluteExpiresAt);

            var stored = await ScalarAsync<bool>(
                owner,
                """
                select idle_expires_at = absolute_expires_at
                   and absolute_expires_at = now() + interval '10 minutes'
                  from public.platform_operator_session
                 where token_hash = @hash
                """,
                transaction,
                ("hash", (object?)(hash)));
            stored.ShouldBeTrue("the absolute end stayed where the session was opened; only idle moved");
            await transaction.RollbackAsync(Token);
        }
    }

    [Fact]
    public async Task Open_SetsIdleToThirtyMinutes_AndAbsoluteToEightHours()
    {
        var subject = UniqueSubject();
        await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        var hash = TokenHash();

        await using var transaction = await owner.BeginTransactionAsync(Token);
        var opened = await OpenSessionAsync(owner, Issuer, subject, hash, null, transaction);
        opened.Outcome.ShouldBe("opened");

        var stored = await ScalarAsync<bool>(
            owner,
            """
            select idle_expires_at = now() + interval '30 minutes'
               and absolute_expires_at = now() + interval '8 hours'
              from public.platform_operator_session
             where token_hash = @hash
            """,
            transaction,
            ("hash", (object?)(hash)));
        stored.ShouldBeTrue("the session opened with 30 minutes idle and 8 hours absolute on the database clock");
        await transaction.RollbackAsync(Token);
    }

    [Fact]
    public async Task Use_Slides_Idle_To_ThirtyMinutesFromNow()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        var hash = TokenHash();
        await using var owner = await OpenOwnerAsync();

        await using var transaction = await owner.BeginTransactionAsync(Token);
        await InsertAsync(owner, transaction, operatorId, hash, "now() + interval '1 minute'", "now() + interval '8 hours'");

        var used = await UseSessionAsync(owner, hash, transaction);
        used.ShouldNotBeNull();

        var stored = await ScalarAsync<bool>(
            owner,
            """
            select idle_expires_at = now() + interval '30 minutes'
               and absolute_expires_at = now() + interval '8 hours'
              from public.platform_operator_session
             where token_hash = @hash
            """,
            transaction,
            ("hash", (object?)(hash)));
        stored.ShouldBeTrue("a live request slides idle to 30 minutes from now and leaves the absolute end alone");
        await transaction.RollbackAsync(Token);
    }

    private static async Task InsertAsync(
        Npgsql.NpgsqlConnection owner,
        Npgsql.NpgsqlTransaction transaction,
        Guid operatorId,
        byte[] hash,
        string idleExpression,
        string absoluteExpression)
    {
        await ExecuteAsync(
            owner,
            $"insert into public.platform_operator_session "
            + $"(operator_id, token_hash, idle_expires_at, absolute_expires_at) "
            + $"values (@operator_id, @hash, {idleExpression}, {absoluteExpression})",
            transaction,
            ("operator_id", (object?)(operatorId)),
            ("hash", (object?)(hash)));
    }
}
