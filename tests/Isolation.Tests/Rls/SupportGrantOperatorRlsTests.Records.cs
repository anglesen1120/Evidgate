using Npgsql;
using Shouldly;
using Xunit;

namespace Isolation.Tests;

/// <summary>The rows a support read, a refused use and an approval leave, or must not leave.</summary>
public sealed partial class SupportGrantOperatorRlsTests
{
    [Fact]
    public async Task SupportReadRecord_RevokeHoldingTheAuditChain_ClosesTheWaitingRead()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Approved, projects: [ProjectA1]);
        var token = TestContext.Current.CancellationToken;

        await using var revoker = await _fixture.OpenSuperuserAsync(database);
        await using var revoke = await revoker.BeginTransactionAsync(token);
        await PostgresIsolationFixture.ExecuteAsync(revoker, $"""
            set local session_replication_role = replica;
            select pg_advisory_xact_lock(hashtext('audit:{OrgA}'));
            update public.support_grant set revoked_at = now() where id = '{grant}';
            """);

        await using var reader = await OperatorAsync(_fixture, database, grant, Operator);
        var record = reader.CaptureErrorAsync(
            "select evidgate.support_read_record('organization', 'o', null, null, null)");
        while (!record.IsCompleted && await _fixture.ScalarAsync<int>(database, """
                   select count(*)::int from pg_catalog.pg_locks
                    where locktype = 'advisory' and not granted
                      and database = (select oid from pg_catalog.pg_database where datname = current_database())
                   """) == 0)
        {
            await Task.Delay(20, token);
        }

        await revoke.CommitAsync(token);

        (await record).SqlState.ShouldBe("EG001", "a revoke that committed first must close the waiting read");
    }

    [Fact]
    public async Task SupportAccessRefused_RepeatedInsideAMinute_WritesOneEvent()
    {
        var database = await WorldAsync();
        var grant = await GrantAsync(database, OrgA, Operator, State.Revoked, projects: [ProjectA1]);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            await using var scope = await OperatorAsync(_fixture, database, null, null);
            await scope.ExecuteAsync($"select evidgate.support_access_refused('{Operator}', '{grant}', null)");
            await scope.CommitAsync();
        }

        (await _fixture.ScalarAsync<int>(database, $"""
            select count(*)::int from public.security_event where details ->> 'grant_id' = '{grant}'
            """)).ShouldBe(1);
    }

    [Fact]
    public async Task SeparationGuard_OperatorFromAnotherIssuer_CannotBeApproved()
    {
        var database = await WorldAsync();
        var other = Guid.CreateVersion7();
        await _fixture.ExecuteAsync(database, $"""
            insert into public.platform_operator (id, issuer, subject)
            values ('{other}', 'https://login.example.test', '{other:N}')
            """);
        var grant = await GrantAsync(database, OrgA, other, State.Requested, projects: [ProjectA1]);

        var error = await Should.ThrowAsync<PostgresException>(() => _fixture.ExecuteAsync(database, $"""
            update public.support_grant set approved_by = '{Approver}', approved_at = now() where id = '{grant}'
            """));

        error.SqlState.ShouldBe("23514");
        error.MessageText.ShouldContain("approver signs in with the identity");
    }
}
