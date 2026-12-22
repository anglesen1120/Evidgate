using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// A failed audit insert rolls the whole change back: the operator row, session row, and session
/// state stay exactly as they were. The forced failure is a BEFORE INSERT trigger on the audit
/// table, installed only on this class's private database.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseAuditRollbackTests(DatabaseFixture fixture)
    : DatabaseOperatorAuthTestBase(fixture, DatabaseIsolation.Dedicated)
{
    private const string InstallFailure =
        """
        create or replace function public.test_fail_operator_audit_insert() returns trigger
        language plpgsql
        set search_path = ''
        as $$
        begin
          raise exception 'forced audit insert failure' using errcode = '23514';
        end
        $$;
        drop trigger if exists test_fail_operator_audit_insert on public.platform_operator_audit;
        create trigger test_fail_operator_audit_insert
          before insert on public.platform_operator_audit
          for each row execute function public.test_fail_operator_audit_insert();
        """;

    private const string RemoveFailure =
        "drop trigger if exists test_fail_operator_audit_insert on public.platform_operator_audit; "
        + "drop function if exists public.test_fail_operator_audit_insert();";

    [Fact]
    public async Task Forced_Audit_Failure_Rolls_Back_An_Operator_Add()
    {
        var subject = UniqueSubject();
        await using var owner = await OpenOwnerAsync();
        await ExecuteAsync(owner, InstallFailure);
        try
        {
            var error = await Should.ThrowAsync<PostgresException>(
                () => ManageAsync(owner, "add", Issuer, subject, Actor()));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

            (await OperatorRowsAsync(owner, subject)).ShouldBe(0L, "the operator insert rolled back with its audit row");
            (await ScalarAsync<long>(owner, "select count(*) from public.platform_operator_audit")).ShouldBe(0L);
        }
        finally
        {
            await ExecuteAsync(owner, RemoveFailure);
        }

        var added = (await ManageAsync(owner, "add", Issuer, subject, Actor())).Single();
        (await AuditCountAsync(owner, added.OperatorId, "operator.add")).ShouldBe(1L);
    }

    [Fact]
    public async Task Forced_Audit_Failure_Rolls_Back_A_Session_Open()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();
        var hash = TokenHash();

        await ExecuteAsync(owner, InstallFailure);
        try
        {
            var error = await Should.ThrowAsync<PostgresException>(
                () => OpenSessionAsync(auth, Issuer, subject, hash));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

            (await SessionCountAsync(owner, Issuer, subject)).ShouldBe(0L, "the session insert rolled back");
            (await SessionStateAsync(owner, hash)).ShouldBeNull();
            (await AuditCountAsync(owner, operatorId, "operator.sign_in")).ShouldBe(0L);
        }
        finally
        {
            await ExecuteAsync(owner, RemoveFailure);
        }

        (await OpenSessionAsync(auth, Issuer, subject, hash)).Outcome.ShouldBe("opened");
    }

    [Fact]
    public async Task Forced_Audit_Failure_Rolls_Back_A_Disable_And_Session_End()
    {
        var subject = UniqueSubject();
        var actor = Actor();
        var operatorId = await AddOperatorAsync(Issuer, subject, actor);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();
        var hash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, hash)).Outcome.ShouldBe("opened");

        await ExecuteAsync(owner, InstallFailure);
        try
        {
            var error = await Should.ThrowAsync<PostgresException>(
                () => ManageAsync(owner, "disable", Issuer, subject, actor));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

            (await ScalarAsync<string>(
                owner,
                "select state from public.platform_operator where id = @id",
                null,
                ("id", (object?)(operatorId)))).ShouldBe("enabled", "the provider-state flip rolled back");
            (await SessionStateAsync(owner, hash)).ShouldBe("live", "the session revocation rolled back");
            (await AuditCountAsync(owner, operatorId, "operator.disable")).ShouldBe(0L);
            (await AuditCountAsync(owner, operatorId, "operator.session.ended_disabled")).ShouldBe(0L);
        }
        finally
        {
            await ExecuteAsync(owner, RemoveFailure);
        }

        var disabled = (await ManageAsync(owner, "disable", Issuer, subject, actor)).Single();
        disabled.State.ShouldBe("disabled");
        (await SessionStateAsync(owner, hash)).ShouldBe("operator_disabled");
    }

    [Fact]
    public async Task Forced_Audit_Failure_Rolls_Back_A_Rotation()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();
        var firstHash = TokenHash();
        var nextHash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, firstHash)).Outcome.ShouldBe("opened");

        await ExecuteAsync(owner, InstallFailure);
        try
        {
            var error = await Should.ThrowAsync<PostgresException>(
                () => OpenSessionAsync(auth, Issuer, subject, nextHash, [firstHash]));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

            (await SessionStateAsync(owner, firstHash)).ShouldBe("live", "the rotation rolled back with its audit row");
            (await SessionStateAsync(owner, nextHash)).ShouldBeNull();
            (await SessionCountAsync(owner, Issuer, subject, liveOnly: true)).ShouldBe(1L);
            (await AuditCountAsync(owner, operatorId, "operator.session.ended_rotated")).ShouldBe(0L);
            (await AuditCountAsync(owner, operatorId, "operator.sign_in")).ShouldBe(1L, "only the first sign-in is audited");
        }
        finally
        {
            await ExecuteAsync(owner, RemoveFailure);
        }

        (await OpenSessionAsync(auth, Issuer, subject, nextHash, [firstHash])).Outcome.ShouldBe("opened");
        (await SessionStateAsync(owner, firstHash)).ShouldBe("rotated");
        (await AuditCountAsync(owner, operatorId, "operator.session.ended_rotated")).ShouldBe(1L);
    }

    [Fact]
    public async Task Forced_Audit_Failure_Rolls_Back_A_Sign_Out()
    {
        var subject = UniqueSubject();
        var operatorId = await AddOperatorAsync(Issuer, subject);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();
        var hash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, hash)).Outcome.ShouldBe("opened");

        await ExecuteAsync(owner, InstallFailure);
        try
        {
            var error = await Should.ThrowAsync<PostgresException>(() => SignOutAsync(auth, hash));
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation);

            (await SessionStateAsync(owner, hash)).ShouldBe("live", "the session stays live when its audit row fails");
            (await AuditCountAsync(owner, operatorId, "operator.sign_out")).ShouldBe(0L);
            (await UseSessionAsync(auth, hash)).ShouldNotBeNull("the rollback left the session usable");
        }
        finally
        {
            await ExecuteAsync(owner, RemoveFailure);
        }

        (await SignOutAsync(auth, hash)).ShouldBeTrue();
        (await SessionStateAsync(owner, hash)).ShouldBe("signed_out");
    }

    private static Task<long> OperatorRowsAsync(NpgsqlConnection owner, string subject) =>
        ScalarAsync<long>(
            owner,
            "select count(*) from public.platform_operator where issuer = @issuer and subject = @subject",
            null,
            ("issuer", (object?)(Issuer)),
            ("subject", (object?)(subject)));
}
