using Evidgate.Testing;
using Npgsql;
using Shouldly;
using Xunit;

namespace Identity.IntegrationTests.Operators;

/// <summary>
/// The provisioning definer's add/disable/list outcomes and its exact-one-audit-row rule. It runs on
/// a private database because the list orders the whole table and the no-op cases compare the audit
/// table's row count.
/// </summary>
[Trait("Category", "Docker")]
public sealed class DatabaseManageTests(DatabaseFixture fixture)
    : DatabaseOperatorAuthTestBase(fixture, DatabaseIsolation.Dedicated)
{
    [Fact]
    public async Task Add_List_Disable_ReEnable_AuditEachChangeOnce()
    {
        var subject = UniqueSubject();
        var actor = Actor();
        await using var owner = await OpenOwnerAsync();

        var added = (await ManageAsync(owner, "add", Issuer, subject, actor)).Single();
        added.State.ShouldBe("enabled");
        added.DisabledAt.ShouldBeNull();
        var operatorId = added.OperatorId;
        (await AuditCountAsync(owner, operatorId, "operator.add")).ShouldBe(1L);

        var repeatedAdd = (await ManageAsync(owner, "add", Issuer, subject, actor)).Single();
        repeatedAdd.OperatorId.ShouldBe(operatorId);
        repeatedAdd.State.ShouldBe("enabled");
        (await AuditCountAsync(owner, operatorId, "operator.add")).ShouldBe(1L, "re-adding an enabled row is no change");

        var list = await ManageAsync(owner, "list", null, null, null);
        list.Select(row => row.OperatorId.ToString()).ShouldBe(
            await ColumnAsync(owner, "select id::text from public.platform_operator order by created_at, id"));
        list.ShouldContain(row => row.Subject == subject && row.State == "enabled");

        var disabled = (await ManageAsync(owner, "disable", Issuer, subject, actor)).Single();
        disabled.State.ShouldBe("disabled");
        disabled.DisabledAt.ShouldNotBeNull();
        (await AuditCountAsync(owner, operatorId, "operator.disable")).ShouldBe(1L);

        var repeatedDisable = (await ManageAsync(owner, "disable", Issuer, subject, actor)).Single();
        repeatedDisable.State.ShouldBe("disabled");
        (await AuditCountAsync(owner, operatorId, "operator.disable")).ShouldBe(1L, "disabling a disabled row is no change");

        var reEnabled = (await ManageAsync(owner, "add", Issuer, subject, actor)).Single();
        reEnabled.OperatorId.ShouldBe(operatorId);
        reEnabled.State.ShouldBe("enabled");
        reEnabled.DisabledAt.ShouldBeNull();
        (await AuditCountAsync(owner, operatorId, "operator.add")).ShouldBe(2L, "re-enabling is one more add row");
        (await AuditCountAsync(owner, operatorId)).ShouldBe(3L, "exactly one audit row per actual change");
    }

    [Fact]
    public async Task Disable_UnknownOperator_WritesNothing()
    {
        var actor = Actor();
        await using var owner = await OpenOwnerAsync();
        var before = await ScalarAsync<long>(owner, "select count(*) from public.platform_operator_audit");

        var rows = await ManageAsync(owner, "disable", Issuer, UniqueSubject(), actor);

        rows.ShouldBeEmpty();
        (await ScalarAsync<long>(owner, "select count(*) from public.platform_operator_audit"))
            .ShouldBe(before, "an unknown operator is not an audited change");
    }

    [Fact]
    public async Task InvalidAction_And_MissingArguments_AreRefused()
    {
        await using var owner = await OpenOwnerAsync();

        foreach (var sql in new[]
        {
            "select * from evidgate.platform_operator_manage('remove', null::text, null::text, null::uuid)",
            "select * from evidgate.platform_operator_manage(null::text, 'https://issuer', 'sub', '00000000-0000-0000-0000-000000000001'::uuid)",
            "select * from evidgate.platform_operator_manage('add', null::text, 'sub', '00000000-0000-0000-0000-000000000001'::uuid)",
            "select * from evidgate.platform_operator_manage('add', 'https://issuer', null::text, '00000000-0000-0000-0000-000000000001'::uuid)",
            "select * from evidgate.platform_operator_manage('add', 'https://issuer', 'sub', null::uuid)",
            "select * from evidgate.platform_operator_manage('disable', null::text, 'sub', '00000000-0000-0000-0000-000000000001'::uuid)",
        })
        {
            var error = await ExpectFailureAsync(owner, sql);
            error.SqlState.ShouldBe(PostgresErrorCodes.InvalidParameterValue, sql);
        }
    }
}
