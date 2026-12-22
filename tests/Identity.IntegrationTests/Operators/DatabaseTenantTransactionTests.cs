using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// Every staff-identity definer refuses a call made inside a tenant transaction: the guard runs
/// before any write and raises 23514, leaving the operator row, session row and trail untouched.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseTenantTransactionTests(DatabaseFixture fixture) : DatabaseOperatorAuthTestBase(fixture)
{
    [Fact]
    public async Task Every_Function_Refuses_A_Tenant_Transaction()
    {
        var subject = UniqueSubject();
        var newSubject = UniqueSubject();
        var actor = Actor();
        var operatorId = await AddOperatorAsync(Issuer, subject, actor);
        await using var owner = await OpenOwnerAsync();
        await using var auth = await OpenAuthAsync();
        var hash = TokenHash();
        (await OpenSessionAsync(auth, Issuer, subject, hash)).Outcome.ShouldBe("opened");
        var org = Guid.CreateVersion7();

        var attempts = new (NpgsqlConnection Connection, string Sql, (string Name, object? Value)[] Args)[]
        {
            (
                owner,
                "select * from evidgate.platform_operator_manage('add', @issuer, @subject, @actor)",
                [("issuer", (object?)(Issuer)), ("subject", (object?)(newSubject)), ("actor", (object?)(actor))]),
            (
                owner,
                "select * from evidgate.platform_operator_manage('list', null, null, null)",
                []),
            (
                owner,
                "select * from evidgate.operator_session_open(@issuer, @subject, @hash, @previous)",
                [("issuer", (object?)(Issuer)), ("subject", (object?)(subject)), ("hash", TokenHash()), ("previous", Array.Empty<byte[]>())]),
            (
                auth,
                "select * from evidgate.operator_session_use(@hashes)",
                [("hashes", (object?)(new[] { hash }))]),
            (
                auth,
                "select evidgate.operator_session_sign_out(@hashes)",
                [("hashes", (object?)(new[] { hash }))]),
            (
                auth,
                "select evidgate.operator_sign_in_refused(@issuer, @subject, 'tenant_mismatch')",
                [("issuer", (object?)(Issuer)), ("subject", (object?)(subject))]),
        };

        foreach (var (connection, sql, args) in attempts)
        {
            var error = await ExpectTenantTransactionFailureAsync(connection, org, sql, args);
            error.SqlState.ShouldBe(PostgresErrorCodes.CheckViolation, sql);
            error.Message.Contains("tenant transaction", StringComparison.Ordinal).ShouldBeTrue(sql);
        }

        (await ScalarAsync<long>(
            owner,
            "select count(*) from public.platform_operator where subject = @subject",
            null,
            ("subject", (object?)(newSubject)))).ShouldBe(0L, "a refused add wrote no operator row");
        (await SessionStateAsync(owner, hash)).ShouldBe("live", "the session survived every refused call");
        (await SessionCountAsync(owner, Issuer, subject)).ShouldBe(1L);
        (await AuditCountAsync(owner, operatorId)).ShouldBe(2L, "only the setup add and sign-in are audited");
    }
}
