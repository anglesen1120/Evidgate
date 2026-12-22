using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// The guard triggers on the two staff tables: an operator's identity never changes and a revoked
/// session is final, while a live session's idle end and revocation stay writable.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseGuardTests(DatabaseFixture fixture) : DatabaseOperatorAuthTestBase(fixture)
{
    [Fact]
    public async Task OperatorGuard_RefusesIdentityChanges_AndTheCheckRefusesHalfDisabledRows()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        var newId = Guid.CreateVersion7();

        foreach (var sql in new[]
        {
            "update public.platform_operator set id = @value where id = @id",
            "update public.platform_operator set issuer = 'https://other.example' where id = @id",
            "update public.platform_operator set subject = 'other-subject' where id = @id",
            "update public.platform_operator set state = 'disabled' where id = @id",
            "update public.platform_operator set disabled_at = now() where id = @id",
        })
        {
            var error = await ExpectFailureAsync(
                owner,
                sql,
                ("id", (object?)(operatorId)),
                ("value", (object?)(newId)));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, sql);
        }

        var row = await ColumnAsync(
            owner,
            "select id || '|' || issuer || '|' || subject || '|' || state || '|' || (disabled_at is null) "
            + "from public.platform_operator where id = @id",
            ("id", (object?)(operatorId)));
        row.ShouldBe([$"{operatorId}|{Issuer}|{subject}|enabled|True"], "every refused update left the row untouched");

        await ExecuteAsync(
            owner,
            "update public.platform_operator set state = 'disabled', disabled_at = now() where id = @id",
            null,
            ("id", (object?)(operatorId)));
        (await ScalarAsync<string>(
            owner,
            "select state from public.platform_operator where id = @id",
            null,
            ("id", (object?)(operatorId)))).ShouldBe("disabled", "a complete disable transition stays legal");
    }

    [Fact]
    public async Task SessionGuard_RefusesIdentityAndAbsoluteChanges_AllowsIdleSlideAndRevocation()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        var otherOperatorId = await AddOperatorAsync(Issuer, UniqueSubject());
        await using var owner = await OpenOwnerAsync();
        var hash = TokenHash();
        var sessionId = await InsertSessionAsync(owner, operatorId, hash);

        foreach (var sql in new[]
        {
            "update public.platform_operator_session set id = @value where token_hash = @hash",
            "update public.platform_operator_session set operator_id = @other where token_hash = @hash",
            "update public.platform_operator_session set token_hash = @replacement where token_hash = @hash",
            "update public.platform_operator_session set created_at = now() where token_hash = @hash",
            "update public.platform_operator_session set absolute_expires_at = absolute_expires_at + interval '1 hour' where token_hash = @hash",
        })
        {
            var error = await ExpectFailureAsync(
                owner,
                sql,
                ("hash", (object?)(hash)),
                ("value", Guid.CreateVersion7()),
                ("other", (object?)(otherOperatorId)),
                ("replacement", TokenHash()));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, sql);
        }

        (await SessionStateAsync(owner, hash)).ShouldBe("live");
        await ExecuteAsync(
            owner,
            "update public.platform_operator_session set last_seen_at = now(), "
            + "idle_expires_at = least(now() + interval '30 minutes', absolute_expires_at) "
            + "where id = @id",
            null,
            ("id", (object?)(sessionId)));

        await ExecuteAsync(
            owner,
            "update public.platform_operator_session set revoked_at = now(), revoke_reason = 'signed_out' "
            + "where id = @id",
            null,
            ("id", (object?)(sessionId)));
        (await SessionStateAsync(owner, hash)).ShouldBe("signed_out");

        foreach (var sql in new[]
        {
            "update public.platform_operator_session set last_seen_at = now() where id = @id",
            "update public.platform_operator_session set revoked_at = null, revoke_reason = null where id = @id",
            "update public.platform_operator_session set revoke_reason = 'rotated' where id = @id",
        })
        {
            var error = await ExpectFailureAsync(owner, sql, ("id", (object?)(sessionId)));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, sql);
        }

        (await SessionStateAsync(owner, hash)).ShouldBe("signed_out", "a revoked session stays final");
    }
}
