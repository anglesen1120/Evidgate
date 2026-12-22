using Evidgate.Testing;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// Disabling an operator and signing out end every live session at the database. The direct-SQL
/// disable case is the one a missing per-request provisioning check in <c>operator_session_use</c>
/// leaves green: sessions stay live when only the operator row is flipped.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseSessionEndTests(DatabaseFixture fixture) : DatabaseOperatorAuthTestBase(fixture)
{
    [Fact]
    public async Task Disable_ThroughManage_EndsAllSessions_AndRefusesTheNextRequest()
    {
        var subject = UniqueSubject();
        var actor = Actor();
        var operatorId = await AddOperatorAsync(Issuer, subject, actor);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();

        var firstHash = TokenHash();
        var secondHash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, firstHash)).Outcome.ShouldBe("opened");
        (await OpenSessionAsync(auth, Issuer, subject, secondHash)).Outcome.ShouldBe("opened");
        (await UseSessionAsync(auth, firstHash)).ShouldNotBeNull();

        var disabled = await ManageAsync(owner, "disable", Issuer, subject, actor);
        disabled.Single().OperatorId.ShouldBe(operatorId);
        disabled.Single().State.ShouldBe("disabled");
        disabled.Single().DisabledAt.ShouldNotBeNull();

        (await SessionCountAsync(owner, Issuer, subject, liveOnly: true)).ShouldBe(0L, "every session of the operator ends");
        (await ScalarAsync<long>(
            owner,
            "select count(*) from public.platform_operator_session "
            + "where operator_id = @id and revoke_reason = 'operator_disabled'",
            null,
            ("id", (object?)(operatorId)))).ShouldBe(2L);

        (await AuditCountAsync(owner, operatorId, "operator.add")).ShouldBe(1L);
        (await AuditCountAsync(owner, operatorId, "operator.disable")).ShouldBe(1L);
        (await AuditCountAsync(owner, operatorId, "operator.session.ended_disabled")).ShouldBe(1L);

        (await UseSessionAsync(auth, firstHash)).ShouldBeNull("the disabled operator's next request is refused");
        (await UseSessionAsync(auth, secondHash)).ShouldBeNull();

        var refusedOpen = await OpenSessionAsync(auth, Issuer, subject, TokenHash());
        refusedOpen.Outcome.ShouldBe("disabled");
        refusedOpen.SessionId.ShouldBeNull();
        (await SessionCountAsync(owner, Issuer, subject)).ShouldBe(2L, "a refused sign-in creates no session row");
        (await AuditCountAsync(owner, operatorId, "operator.sign_in.refused")).ShouldBe(1L);

        var again = await ManageAsync(owner, "disable", Issuer, subject, actor);
        again.Single().State.ShouldBe("disabled");
        (await AuditCountAsync(owner, operatorId, "operator.disable")).ShouldBe(1L, "a repeated disable is no change");
        (await AuditCountAsync(owner, operatorId, "operator.session.ended_disabled")).ShouldBe(1L);
    }

    [Fact]
    public async Task OwnerSqlDisabled_WithLiveSessions_OperatorSessionUseStillRefuses()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();

        var hash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, hash)).Outcome.ShouldBe("opened");

        // Provisioning state flips outside the definer, so no session was revoked by the write itself.
        await ExecuteAsync(
            owner,
            "update public.platform_operator set state = 'disabled', disabled_at = now() where id = @id",
            null,
            ("id", (object?)(operatorId)));
        (await SessionStateAsync(owner, hash)).ShouldBe("live", "owner SQL leaves the session row live");

        // A per-request provisioning check in operator_session_use is what refuses this request.
        (await UseSessionAsync(auth, hash)).ShouldBeNull("use re-reads the operator state on every request");
        (await SessionStateAsync(owner, hash)).ShouldBe("operator_disabled", "the refused use ends the live session");
        (await AuditCountAsync(owner, operatorId, "operator.session.ended_disabled")).ShouldBe(1L);

        (await UseSessionAsync(auth, hash)).ShouldBeNull();
        (await AuditCountAsync(owner, operatorId, "operator.session.ended_disabled")).ShouldBe(1L, "a replay adds no row");

        var refusedOpen = await OpenSessionAsync(auth, Issuer, subject, TokenHash());
        refusedOpen.Outcome.ShouldBe("disabled");
        refusedOpen.SessionId.ShouldBeNull();
        (await AuditCountAsync(owner, operatorId, "operator.sign_in.refused")).ShouldBe(1L);
    }

    [Fact]
    public async Task SignOut_RevokesOnce_IsIdempotent_AndReplayedCookieFails()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();

        var hash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, hash)).Outcome.ShouldBe("opened");
        (await UseSessionAsync(auth, hash)).ShouldNotBeNull("the session is live before sign-out");

        (await SignOutAsync(auth, hash)).ShouldBeTrue();
        (await SessionStateAsync(owner, hash)).ShouldBe("signed_out");
        (await UseSessionAsync(auth, hash)).ShouldBeNull("a replayed cookie after sign-out opens nothing");
        (await AuditCountAsync(owner, operatorId, "operator.sign_out")).ShouldBe(1L);

        (await SignOutAsync(auth, hash)).ShouldBeFalse("signing out the same cookie again is a no-op");
        (await AuditCountAsync(owner, operatorId, "operator.sign_out")).ShouldBe(1L);

        (await SignOutAsync(auth, TokenHash())).ShouldBeFalse("an unknown cookie writes nothing");
        (await AuditCountAsync(owner, operatorId, "operator.sign_out")).ShouldBe(1L);
    }
}
